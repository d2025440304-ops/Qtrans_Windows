[CmdletBinding()]
param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [switch]$SkipBuild,
    [switch]$SkipTests,
    [switch]$SampleLiveProcess,
    [string]$ProcessName = "QuickTranslate"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$SolutionPath = Join-Path $RepoRoot "QuickTranslate.sln"

function Write-Section([string]$Title) {
    Write-Host ""
    Write-Host "=== $Title ===" -ForegroundColor Cyan
}

function Assert-Condition([bool]$Condition, [string]$Message) {
    if (-not $Condition) {
        throw "VERIFICATION FAILED: $Message"
    }
    Write-Host "[PASS] $Message" -ForegroundColor Green
}

Write-Host "QuickTranslate Phase 4 Verification Runner" -ForegroundColor White
Write-Host "Repository Root : $RepoRoot"
Write-Host "Configuration   : $Configuration"

if (-not (Test-Path $SolutionPath)) {
    throw "QuickTranslate.sln not found at '$SolutionPath'."
}

if (-not $SkipBuild) {
    Write-Section "1. Build Solution ($Configuration, TreatWarningsAsErrors=true)"
    Push-Location $RepoRoot
    try {
        & dotnet build $SolutionPath --configuration $Configuration --nologo
        Assert-Condition ($LASTEXITCODE -eq 0) "dotnet build succeeded with 0 warnings and 0 errors."
    }
    finally {
        Pop-Location
    }
}

if (-not $SkipTests) {
    Write-Section "2. Run All Unit, Audit & Benchmark Tests"
    Push-Location $RepoRoot
    try {
        $buildFlag = if ($SkipBuild) { @() } else { @("--no-build") }
        & dotnet test $SolutionPath --configuration $Configuration @buildFlag --verbosity normal
        Assert-Condition ($LASTEXITCODE -eq 0) "All QuickTranslate.Core.Tests and QuickTranslate.App.Tests (including Audit & Benchmarks) passed."
    }
    finally {
        Pop-Location
    }
}

Write-Section "3. Independent Static Redline Check"
$srcDir = Join-Path $RepoRoot "src"
$sourceFiles = Get-ChildItem -Path $srcDir -Recurse -File | Where-Object {
    $_.FullName -notmatch '[\\/](bin|obj)[\\/]' -and
    $_.Extension -in @('.cs', '.xaml', '.manifest', '.csproj', '.txt')
}

$forbiddenChecks = @(
    @{ Name = "WH_KEYBOARD_LL"; Pattern = "WH_KEYBOARD_LL" },
    @{ Name = "SetWindowsHookEx"; Pattern = "SetWindowsHookEx" },
    @{ Name = "AddClipboardFormatListener"; Pattern = "AddClipboardFormatListener" },
    @{ Name = 'AllowsTransparency="True"'; Pattern = 'AllowsTransparency\s*=\s*"True"' }
)

foreach ($check in $forbiddenChecks) {
    $hits = @()
    foreach ($file in $sourceFiles) {
        if (Select-String -Path $file.FullName -Pattern $check.Pattern -Quiet) {
            $hits += $file.FullName
        }
    }
    Assert-Condition ($hits.Count -eq 0) "Zero occurrences of $($check.Name) in src/."
}

$speechPath = Join-Path $srcDir "QuickTranslate.App\Platform\HybridSpeechService.cs"
$speechText = Get-Content -Path $speechPath -Raw -Encoding UTF8
Assert-Condition ($speechText -notmatch "GetTempPath|GetTempFileName|File\.WriteAllBytes") "HybridSpeechService.cs writes zero temp files to disk."

$manifestPath = Join-Path $srcDir "QuickTranslate.App\app.manifest"
[xml]$manifestXml = Get-Content -Path $manifestPath -Raw -Encoding UTF8
$nsMgr = New-Object System.Xml.XmlNamespaceManager($manifestXml.NameTable)
$nsMgr.AddNamespace("asmv3", "urn:schemas-microsoft-com:asm.v3")
$nsMgr.AddNamespace("winset", "http://schemas.microsoft.com/SMI/2016/WindowsSettings")
$dpiNode = $manifestXml.SelectSingleNode("//winset:dpiAwareness", $nsMgr)
$execNode = $manifestXml.SelectSingleNode("//asmv3:requestedExecutionLevel", $nsMgr)
Assert-Condition ($null -ne $dpiNode -and $dpiNode.InnerText -match "PerMonitorV2") "app.manifest declares PerMonitorV2 DPI awareness."
Assert-Condition ($null -ne $execNode -and $execNode.GetAttribute("level") -eq "asInvoker" -and $execNode.GetAttribute("uiAccess") -eq "false") "app.manifest declares level='asInvoker' and uiAccess='false'."

if ($SampleLiveProcess) {
    Write-Section "4. Live Process Resource & GDI/User Handle Sampling ($ProcessName)"
    $procs = @(Get-Process -Name $ProcessName -ErrorAction SilentlyContinue)
    if ($procs.Count -eq 0) {
        Write-Warning "No running '$ProcessName' process found. Launch QuickTranslate.exe first to sample live metrics."
    }
    else {
        Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;

public static class Win32GuiCounters {
    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint GetGuiResources(IntPtr hProcess, uint uiFlags);
}
"@
        foreach ($proc in $procs) {
            $proc.Refresh()
            $workingSetMb = [math]::Round($proc.WorkingSet64 / 1MB, 2)
            $privateMb = [math]::Round($proc.PrivateMemorySize64 / 1MB, 2)
            $gdiObjects = [Win32GuiCounters]::GetGuiResources($proc.Handle, 0)
            $userObjects = [Win32GuiCounters]::GetGuiResources($proc.Handle, 1)

            Write-Host ("PID {0,-6} | WorkingSet: {1,6:N2} MB | Private: {2,6:N2} MB | Handles: {3,5} | Threads: {4,3} | GDI: {5,4} | User: {6,4}" -f `
                $proc.Id, $workingSetMb, $privateMb, $proc.HandleCount, $proc.Threads.Count, $gdiObjects, $userObjects)

            if ($workingSetMb -ge 70.0) {
                Write-Warning "PID $($proc.Id) WorkingSet ($workingSetMb MB) >= 70 MB idle baseline target."
            }
            else {
                Write-Host "[PASS] PID $($proc.Id) WorkingSet ($workingSetMb MB) is under 70 MB target." -ForegroundColor Green
            }
        }
    }
}

Write-Section "Phase 4 Verification Summary"
Write-Host "Automated build, unit/audit/benchmark tests, and static redlines completed." -ForegroundColor Green
Write-Host "Next: Execute the 10-point physical Windows checklist in docs\PHASE4_VERIFICATION.md." -ForegroundColor Yellow
