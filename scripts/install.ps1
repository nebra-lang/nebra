# Installer for the nebra CLI on Windows (PowerShell 5.1+).
#
# Detects the host architecture (x64 / arm64), downloads the matching release
# archive from https://github.com/nebra-lang/nebra/releases/latest, puts the
# binaries into %LOCALAPPDATA%\Nebra, and appends that directory to the user PATH
# so `nebra` works in every new shell. Only the `nebra.exe` and `neb.exe` of an
# earlier installation are replaced in an existing directory, everything else in
# it stays. Honour these env vars / parameters to override:
#   $env:NEBRA_INSTALL_DIR  - where to put the binaries (default %LOCALAPPDATA%\Nebra)
#   $env:NEBRA_VERSION      - install a specific tag    (default: latest)
#
# Usage: irm https://raw.githubusercontent.com/nebra-lang/nebra/master/scripts/install.ps1 | iex

#Requires -Version 5.1
[CmdletBinding()]
param(
    [string] $InstallDir = $(if ($env:NEBRA_INSTALL_DIR) { $env:NEBRA_INSTALL_DIR } else { Join-Path $env:LOCALAPPDATA "Nebra" }),
    [string] $Tag        = $(if ($env:NEBRA_VERSION) { $env:NEBRA_VERSION } else { "latest" })
)

function Install-Nebra {
    param([string] $InstallDir, [string] $Tag)

    $ErrorActionPreference = "Stop"
    $ProgressPreference    = "SilentlyContinue"
    $repo = "nebra-lang/nebra"

    function Write-Info($message) { Write-Host "==> $message" -ForegroundColor Cyan }

    # Appends a directory to the PATH of the user and returns whether it was missing there. The value
    # is read and written as it is stored, so entries such as %USERPROFILE%\bin keep their variable.
    # The registry does not tell running programs about the change, setting any variable does.
    function Add-ToUserPath([string] $directory) {
        $environment = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey("Environment", $true)
        try {
            $stored = [string] $environment.GetValue("Path", "", [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
            $known  = $stored.Split(";") | ForEach-Object { [Environment]::ExpandEnvironmentVariables($_) }
            if ($known -contains $directory) { return $false }

            $kind = if ($environment.GetValueNames() -contains "Path") { $environment.GetValueKind("Path") } else { [Microsoft.Win32.RegistryValueKind]::ExpandString }
            $path = if ($stored) { "$($stored.TrimEnd(';'));$directory" } else { $directory }
            $environment.SetValue("Path", $path, $kind)
        } finally {
            $environment.Close()
        }

        $notice = "NEBRA_INSTALLER_$([System.Guid]::NewGuid().ToString('N'))"
        [Environment]::SetEnvironmentVariable($notice, "1", "User")
        [Environment]::SetEnvironmentVariable($notice, [NullString]::Value, "User")
        return $true
    }

    $arch = switch ($env:PROCESSOR_ARCHITECTURE) {
        "AMD64" { "x64" }
        "ARM64" { "arm64" }
        default { throw "Unsupported architecture: $($env:PROCESSOR_ARCHITECTURE)" }
    }
    $archive = "nebra-win-$arch.zip"

    if ($Tag -eq "latest") {
        Write-Info "Resolving latest release tag..."
        try {
            $headers = @{ "User-Agent" = "nebra-installer"; "Accept" = "application/vnd.github+json" }
            $release = Invoke-RestMethod -Uri "https://api.github.com/repos/$repo/releases/latest" -Headers $headers
            $Tag = $release.tag_name
        } catch {
            throw "Could not query the GitHub API: $($_.Exception.Message)"
        }
        if (-not $Tag) { throw "Could not determine latest release tag." }
    }

    $url = "https://github.com/$repo/releases/download/$Tag/$archive"
    $temporary = Join-Path ([System.IO.Path]::GetTempPath()) "nebra-install-$([System.Guid]::NewGuid().ToString('N'))"
    New-Item -ItemType Directory -Path $temporary | Out-Null
    try {
        Write-Info "Downloading $archive ($Tag)..."
        $archivePath = Join-Path $temporary $archive
        try {
            Invoke-WebRequest -Uri $url -OutFile $archivePath -UseBasicParsing
        } catch {
            throw "Download failed: $url ($($_.Exception.Message))"
        }

        $checksumPath = "$archivePath.sha256"
        $hasChecksum = $true
        try {
            Invoke-WebRequest -Uri "$url.sha256" -OutFile $checksumPath -UseBasicParsing
        } catch {
            if ([int] $_.Exception.Response.StatusCode -ne 404) {
                throw "Could not download the checksum: $url.sha256 ($($_.Exception.Message))"
            }
            $hasChecksum = $false
            Write-Info "The release has no checksum for $archive, so the download is not verified."
        }
        if ($hasChecksum) {
            Write-Info "Verifying checksum..."
            $expected = ((Get-Content -LiteralPath $checksumPath -Raw) -split '\s+')[0]
            $actual   = (Get-FileHash -LiteralPath $archivePath -Algorithm SHA256 -ErrorAction Stop).Hash
            if ($expected -ne $actual) {
                throw "The checksum of $archive does not match the one of the release. Nothing was installed."
            }
        }

        $content = Join-Path $temporary "content"
        Expand-Archive -LiteralPath $archivePath -DestinationPath $content -Force -ErrorAction Stop
        if (-not (Test-Path -LiteralPath (Join-Path $content "nebra.exe") -PathType Leaf)) {
            throw "$archive does not contain nebra.exe. Nothing was installed."
        }

        Write-Info "Installing to $InstallDir..."
        New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null
        $InstallDir = (Resolve-Path -LiteralPath $InstallDir).ProviderPath

        foreach ($name in "nebra.exe", "neb.exe") {
            $source = Join-Path $content $name
            $target = Join-Path $InstallDir $name
            $previous = "$target.old"
            if (-not (Test-Path -LiteralPath $source)) { continue }
            if (Test-Path -LiteralPath $target) {
                if ($name -eq "neb.exe" -and (Get-Item -LiteralPath $target).VersionInfo.OriginalFilename -ne "nebra.dll") {
                    Write-Info "$target belongs to another program and stays as it is. Use nebra in place of neb."
                    continue
                }
                if (Test-Path -LiteralPath $previous) { Remove-Item -LiteralPath $previous -Force }
                Move-Item -LiteralPath $target -Destination $previous
            }
            try {
                Copy-Item -LiteralPath $source -Destination $target
            } catch {
                if (Test-Path -LiteralPath $previous) { Move-Item -LiteralPath $previous -Destination $target -Force }
                throw
            }
            if (Test-Path -LiteralPath $previous) { Remove-Item -LiteralPath $previous -Force -ErrorAction SilentlyContinue }
        }

        foreach ($name in "LICENSE", "README.md") {
            $source = Join-Path $content $name
            $target = Join-Path $InstallDir $name
            if ((Test-Path -LiteralPath $source) -and -not (Test-Path -LiteralPath $target)) {
                Copy-Item -LiteralPath $source -Destination $target
            }
        }

        if (Add-ToUserPath $InstallDir) {
            Write-Info "Added $InstallDir to user PATH."
            Write-Info "Restart your shell (or VSCode / your IDE) for new sessions to see nebra."
        } else {
            Write-Info "$InstallDir already on user PATH."
        }
        if ($env:PATH.Split(";") -notcontains $InstallDir) { $env:PATH = "$env:PATH;$InstallDir" }
    } finally {
        Remove-Item -LiteralPath $temporary -Recurse -Force -ErrorAction SilentlyContinue
    }

    Write-Host ""
    Write-Info "nebra $Tag installed."
    Write-Info "Try: nebra version"
}

Install-Nebra -InstallDir $InstallDir -Tag $Tag
