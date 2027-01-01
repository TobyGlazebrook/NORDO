# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.

# Builds OpenFreq's client with the companion link added. Needs git and the .NET 10 SDK.
param(
    # Must match your server's version: OpenFreq refuses a client whose first two numbers differ.
    [string] $Version = '1.2.4',
    [string] $Source = (Join-Path ([IO.Path]::GetTempPath()) "openfreq-$Version"),
    [string] $Output = (Join-Path $PWD 'OpenFreq-Companion')
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

$exe = Join-Path $Output 'OpenFreq.Client.exe'
if (Get-Process OpenFreq.Client -ErrorAction SilentlyContinue | Where-Object Path -eq $exe) { throw 'Close OpenFreq first, because this replaces it.' }

if (Test-Path $Source) {
    # The usual folder only holds an earlier download. One chosen with -Source might hold someone's work.
    if ($PSBoundParameters.ContainsKey('Source')) { throw "$Source already exists. Delete it, or choose another folder with -Source." }
    Write-Host "Replacing the earlier download in $Source"
    Remove-Item $Source -Recurse -Force
}

# OpenFreq fetches its audio library over SSH, which needs a GitHub account. HTTPS doesn't.
$https = 'url.https://github.com/.insteadOf=git@github.com:'
git -c advice.detachedHead=false clone --quiet --depth 1 --branch "v$Version" https://github.com/UOAF/OpenFreq.git $Source
git -C $Source -c $https submodule update --init --recursive
git -C $Source apply --whitespace=nowarn (Join-Path $PSScriptRoot 'companion-link.patch')

dotnet publish "$Source/OpenFreq.Client/OpenFreq.Client.csproj" -c Release -r win-x64 --self-contained true `
    -p:DebugType=none "-p:InformationalVersion=$Version" -o $Output
Copy-Item "$Source/libs/OpenFreqAudio/OpenFreqAudio/Assets/windows/*.dll" $Output
Write-Host "Built $exe"
