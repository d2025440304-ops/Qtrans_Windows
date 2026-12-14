# QuickTranslate for Windows — Code Signing & SmartScreen Strategy

This document defines the Windows code-signing lifecycle, Microsoft Defender SmartScreen mitigation, and false-positive prevention/remediation procedures for QuickTranslate for Windows (`WIN-ADR-010`, Phase 5).

---

## 1. Current State: Unsigned Releases & First-Run Guidance

Until a production Authenticode certificate or Azure Trusted Signing profile is provisioned, GitHub Releases ship unsigned `.exe` installers (`QuickTranslate-Setup-<ver>-win-{x64,arm64}.exe`) and portable `.zip` archives (`QuickTranslate-portable-win-{x64,arm64}.zip`).

### Expected Windows Behavior on Unsigned Binaries

- **Microsoft Defender SmartScreen** displays *"Windows protected your PC"* because the binary lacks an established Authenticode reputation.
- **User-Facing First-Run Instructions** (also bundled in `packaging/portable/README.txt` and Release Notes):
  1. Download the archive or installer exclusively from the official GitHub Releases page.
  2. Verify the SHA-256 checksum published alongside the release assets (`certutil -hashfile <file> SHA256` or PowerShell `Get-FileHash <file> -Algorithm SHA256`).
  3. On the SmartScreen prompt, click **More info** (详细信息) → **Run anyway** (仍要运行).

---

## 2. Clean-Binary & Anti-AV Architecture Guarantees

QuickTranslate minimizes heuristic false positives by design (enforced by automated tests in `StaticComplianceAuditTests`):

| Threat Vector / Heuristic | QuickTranslate Design Guarantee |
|---|---|
| Keylogger heuristic (`WH_KEYBOARD_LL`) | **Prohibited.** Uses official `RegisterHotKey` + `MOD_NOREPEAT` via hidden `HwndSource`. |
| Clipboard spyware heuristic (`AddClipboardFormatListener`) | **Prohibited.** No persistent clipboard listener; clipboard fallback only runs on-demand after explicit hotkey and empty UIA selection, with `Win+V` privacy exclusion formats. |
| Single-file temp self-extraction (`%TEMP%\.net\*`) | **Disabled.** Published as non-single-file `--self-contained true` directory (and wrapped in standard Inno Setup 6 LZMA2 installer). |
| UAC elevation / UIAccess bypass | **Prohibited.** `app.manifest` enforces `<requestedExecutionLevel level="asInvoker" uiAccess="false"/>`. |
| Plaintext credential storage | **Prohibited.** LDFY API key is stored only via Win32 `CredWriteW` in Windows Credential Manager. |

---

## 3. Local Self-Signed Test Certificate Workflow (QA / Internal Testing)

For local testing of signed-binary behavior (e.g., verifying Inno Setup upgrade paths or SmartScreen prompts on test VMs):

```powershell
# 1. Create a self-signed Authenticode code-signing certificate in CurrentUser\My
$cert = New-SelfSignedCertificate `
  -Type CodeSigningCert `
  -Subject "CN=QuickTranslate Dev Test" `
  -KeyUsage DigitalSignature `
  -FriendlyName "QuickTranslate Local Dev" `
  -CertStoreLocation "Cert:\CurrentUser\My" `
  -NotAfter (Get-Date).AddYears(1)

# 2. Export public certificate (.cer) to trust on local test VMs (TrustedRoot / TrustedPublisher)
Export-Certificate -Cert $cert -FilePath .\artifacts\QuickTranslate-DevTest.cer

# 3. Sign published app binary and Inno Setup installer with Windows SDK signtool.exe
$signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" |
  Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName

& $signtool sign /fd SHA256 /sha1 $cert.Thumbprint /tr http://timestamp.digicert.com /td SHA256 `
  .\artifacts\publish\win-x64\QuickTranslate.exe

& $signtool sign /fd SHA256 /sha1 $cert.Thumbprint /tr http://timestamp.digicert.com /td SHA256 `
  .\artifacts\packages\QuickTranslate-Setup-1.0.0-win-x64.exe
```

> **Note:** Self-signed certificates only remove SmartScreen warnings on machines where `.cer` is explicitly imported into `LocalMachine\Root` and `LocalMachine\TrustedPublisher`. Never commit `.pfx` or private keys to git.

---

## 4. Production Signing Roadmap

### Option A: Azure Trusted Signing (Recommended for Open-Source / Individual Maintainers)

- **Why:** Immediate Microsoft SmartScreen reputation alignment, no hardware USB token required in GitHub Actions, OIDC federated authentication (`azure/login@v2` + `azure/trusted-signing-action@v0`).
- **Signing Scope:**
  1. Sign `QuickTranslate.exe` (and optionally `QuickTranslate*.dll`) **before** assembling portable ZIPs and compiling `QuickTranslate.iss`.
  2. Sign the resulting `QuickTranslate-Setup-*.exe` installers **after** `ISCC.exe` completes (or configure Inno Setup `SignTool=` directive).
  3. Always use RFC 3161 SHA-256 timestamping (`/td SHA256 /tr http://timestamp.acs.microsoft.com`) so signatures remain valid after certificate rotation.

### Option B: OV / EV Authenticode Certificate (Hardware Token / Cloud HSM)

- **EV Certificate / Cloud HSM (Digicert KeyLocker, SSL.com eSigner, Sectigo):** Required if publishing outside Azure Trusted Signing with instant SmartScreen reputation.
- **OV Certificate:** Gradually builds SmartScreen reputation across release downloads. Store credentials exclusively in GitHub Actions Encrypted Secrets and invoke signing only on tagged release builds (`refs/tags/v*`).

---

## 5. Microsoft Security Intelligence False-Positive Submission Checklist

Before tagging a public release (or whenever Windows Defender / SmartScreen flags a new release binary):

1. **Run Full Gate Locally / in CI:**
   - Confirm `StaticComplianceAuditTests` passes `100%` (zero `WH_KEYBOARD_LL`, zero `AddClipboardFormatListener`, `asInvoker` manifest, zero plaintext secrets).
   - Confirm Release binaries are built cleanly via GitHub Actions `windows-latest` from the tagged commit.
2. **Collect Required Artifacts:**
   - Exact SHA-256 hashes of `QuickTranslate.exe` (`win-x64`, `win-arm64`) and `QuickTranslate-Setup-*.exe`.
   - Clean reproduction steps and source repository URL.
3. **Submit to Microsoft Security Intelligence (WDSI):**
   - Portal: <https://www.microsoft.com/en-us/wdsi/filesubmission>
   - Choose **"Software developer"** → **"Microsoft Defender Antivirus"** / **"Microsoft Defender SmartScreen"**.
   - Upload **both** `QuickTranslate.exe` and the Inno Setup installer `QuickTranslate-Setup-*.exe` (if under size limit) and select **"Incorrectly detected as malware/malicious"**.
   - Include a concise technical note explaining that `SendInput` is strictly user-initiated on explicit hotkey when UIA selection is empty and terminal/RDP processes are excluded.
4. **Verify Definition Update:**
   - After Microsoft clears the submission, verify with updated Defender signatures (`MpCmdRun.exe -SignatureUpdate` + `MpCmdRun.exe -Scan -ScanType 3 -File <path>`) and record the clearance ticket ID in the release notes.
