[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    [string]$Version = "",
    [switch]$SkipTests,
    [switch]$SkipInstaller
)

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.IO.Compression.FileSystem

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$SlnPath = Join-Path $RepoRoot "QuickTranslate.sln"
$AppCsprojPath = Join-Path $RepoRoot "src\QuickTranslate.App\QuickTranslate.App.csproj"
$IssPath = Join-Path $RepoRoot "packaging\installer\QuickTranslate.iss"
$PortableDir = Join-Path $RepoRoot "packaging\portable"
$ArtifactsRoot = Join-Path $RepoRoot "artifacts"
$PublishRoot = Join-Path $ArtifactsRoot "publish"
$StagingRoot = Join-Path $ArtifactsRoot "portable-staging"
$PackagesDir = Join-Path $ArtifactsRoot "packages"

function Assert-LastExitCode {
    param([string]$StepName)
    if ($LASTEXITCODE -ne 0) {
        throw "$StepName failed with exit code $LASTEXITCODE."
    }
}

function Resolve-AppVersion {
    param([string]$ExplicitVersion, [string]$CsprojPath)
    if (-not [string]::IsNullOrWhiteSpace($ExplicitVersion)) {
        return $ExplicitVersion.Trim()
    }
    if (Test-Path $CsprojPath) {
        [xml]$proj = Get-Content -Path $CsprojPath -Raw -Encoding UTF8
        $verNode = $proj.Project.PropertyGroup.Version | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1
        if ($verNode) {
            return $verNode.Trim()
        }
    }
    return "0.1.0"
}

function Find-Iscc {
    $candidates = @(
        (Join-Path ${env:ProgramFiles(x86)} "Inno Setup 6\ISCC.exe"),
        (Join-Path $env:ProgramFiles "Inno Setup 6\ISCC.exe")
    )

    if (-not [string]::IsNullOrWhiteSpace($env:ChocolateyInstall)) {
        $candidates += (Join-Path $env:ChocolateyInstall "lib\innosetup\tools\ISCC.exe")
        $candidates += (Join-Path $env:ChocolateyInstall "bin\iscc.exe")
    }
    $candidates += "C:\ProgramData\chocolatey\bin\iscc.exe"

    foreach ($candidate in $candidates) {
        if (-not [string]::IsNullOrWhiteSpace($candidate) -and (Test-Path $candidate)) {
            return $candidate
        }
    }

    $cmd = Get-Command iscc -ErrorAction SilentlyContinue
    if ($cmd) {
        return $cmd.Source
    }

    return $null
}

$ResolvedVersion = Resolve-AppVersion -ExplicitVersion $Version -CsprojPath $AppCsprojPath
Write-Host "==> QuickTranslate Release Packaging (Configuration=$Configuration, Version=$ResolvedVersion)"

Push-Location $RepoRoot
try {
    Write-Host "==> Restoring solution..."
    & dotnet restore $SlnPath
    Assert-LastExitCode "dotnet restore"

    Write-Host "==> Building solution ($Configuration)..."
    & dotnet build $SlnPath --configuration $Configuration --no-restore
    Assert-LastExitCode "dotnet build"

    if (-not $SkipTests) {
        Write-Host "==> Running tests ($Configuration)..."
        & dotnet test $SlnPath --configuration $Configuration --no-build --verbosity normal
        Assert-LastExitCode "dotnet test"
    }

    New-Item -ItemType Directory -Force -Path $PublishRoot | Out-Null
    New-Item -ItemType Directory -Force -Path $StagingRoot | Out-Null
    New-Item -ItemType Directory -Force -Path $PackagesDir | Out-Null

    $targets = @(
        @{ Arch = "x64"; Rid = "win-x64"; ReadyToRun = $true },
        @{ Arch = "arm64"; Rid = "win-arm64"; ReadyToRun = $false }
    )

    foreach ($t in $targets) {
        $rid = $t.Rid
        $publishDir = Join-Path $PublishRoot $rid
        if (Test-Path $publishDir) {
            Remove-Item -Recurse -Force $publishDir
        }

        Write-Host "==> Publishing $rid (self-contained, ReadyToRun=$($t.ReadyToRun))..."
        $publishArgs = @(
            "publish", $AppCsprojPath,
            "-c", $Configuration,
            "-r", $rid,
            "--self-contained", "true",
            "-o", $publishDir
        )
        if ($t.ReadyToRun) {
            $publishArgs += "-p:PublishReadyToRun=true"
        }

        & dotnet @publishArgs
        Assert-LastExitCode "dotnet publish ($rid)"

        # Assemble portable ZIP using ZipFile API so dotfile '.portable' is always included
        $stageDir = Join-Path $StagingRoot $rid
        if (Test-Path $stageDir) {
            Remove-Item -Recurse -Force $stageDir
        }
        New-Item -ItemType Directory -Force -Path $stageDir | Out-Null
        Copy-Item -Path (Join-Path $publishDir "*") -Destination $stageDir -Recurse -Force
        Copy-Item -Path (Join-Path $PortableDir ".portable") -Destination (Join-Path $stageDir ".portable") -Force
        Copy-Item -Path (Join-Path $PortableDir "README.txt") -Destination (Join-Path $stageDir "README.txt") -Force

        $zipName = "QuickTranslate-portable-$rid.zip"
        $zipPath = Join-Path $PackagesDir $zipName
        if (Test-Path $zipPath) {
            Remove-Item -Force $zipPath
        }

        Write-Host "==> Creating portable archive $zipName..."
        [System.IO.Compression.ZipFile]::CreateFromDirectory(
            $stageDir,
            $zipPath,
            [System.IO.Compression.CompressionLevel]::Optimal,
            $false
        )

        # Verify critical files inside ZIP
        $archive = [System.IO.Compression.ZipFile]::OpenRead($zipPath)
        try {
            $entryNames = $archive.Entries | ForEach-Object { $_.FullName }
            foreach ($required in @(".portable", "README.txt", "QuickTranslate.exe")) {
                if ($entryNames -notcontains $required) {
                    throw "Portable archive '$zipName' is missing required entry '$required'."
                }
            }
        }
        finally {
            $archive.Dispose()
        }

        if ((Get-Item $zipPath).Length -le 0) {
            throw "Portable archive '$zipPath' is empty."
        }
    }

    if (-not $SkipInstaller) {
        $iscc = Find-Iscc
        if (-not $iscc) {
            throw "ISCC.exe (Inno Setup 6) not found. Install Inno Setup 6 or pass -SkipInstaller."
        }
        Write-Host "==> Using ISCC: $iscc"

        foreach ($t in $targets) {
            $arch = $t.Arch
            $rid = $t.Rid
            $publishDir = Join-Path $PublishRoot $rid

            Write-Host "==> Compiling Inno Setup installer for $rid..."
            & $iscc `
                "/DArch=$arch" `
                "/DAppVersion=$ResolvedVersion" `
                "/DPublishDir=$publishDir" `
                "/DOutputDir=$PackagesDir" `
                $IssPath
            Assert-LastExitCode "ISCC.exe ($rid)"

            $expectedExe = Join-Path $PackagesDir "QuickTranslate-Setup-$ResolvedVersion-$rid.exe"
            if (-not (Test-Path $expectedExe) -or (Get-Item $expectedExe).Length -le 0) {
                throw "Expected installer '$expectedExe' was not generated or is empty."
            }
        }
    }

    Write-Host ""
    Write-Host "==> Generated packages in ${PackagesDir}:"
    Get-ChildItem -Path $PackagesDir | ForEach-Object {
        $mb = [math]::Round($_.Length / 1MB, 2)
        Write-Host ("    - {0} ({1} MB)" -f $_.Name, $mb)
    }
}
finally {
    Pop-Location
}
