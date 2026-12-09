param([Parameter(Mandatory=$true)][string]$Out)
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force $Out | Out-Null
$outPath = (Resolve-Path $Out).Path
$scratch = Join-Path ([System.IO.Path]::GetTempPath()) ([Guid]::NewGuid().ToString())
$package = Join-Path $scratch 'stage/LabRelay Desktop'
New-Item -ItemType Directory -Force $package | Out-Null
try {
    dotnet publish "$PSScriptRoot/../LabRelayDesktop.csproj" -c Release -r win-x64 --self-contained true -o "$package"
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }
    Get-ChildItem -Path $package -Recurse -Filter *.pdb | Remove-Item -Force
    @'
LabRelay Desktop for Windows x64
Extract the entire ZIP. Double-click LabRelayDesktop.exe inside this folder.
No .NET installation is needed. This is an unsigned independent portfolio demo.
Uses synthetic data and starts two local .NET processes while the demo runs.
'@ | Set-Content (Join-Path $package 'START HERE.txt')
    $archive = Join-Path $outPath 'LabRelay-Desktop-Windows-x64.zip'
    Compress-Archive -Path $package -DestinationPath $archive -CompressionLevel Optimal
    $extracted = Join-Path $scratch 'extracted'
    Expand-Archive -Path $archive -DestinationPath $extracted
    $binary = Join-Path $extracted 'LabRelay Desktop/LabRelayDesktop.exe'
    $result = Join-Path $scratch 'proof.txt'
    $process = Start-Process -FilePath $binary -ArgumentList @('--verify', ('"' + $result + '"')) -PassThru
    if (!$process.WaitForExit(90000)) {
        $process.Kill($true)
        throw 'Packaged diagnostic timed out'
    }
    if (Test-Path $result) { Get-Content $result }
    if ($process.ExitCode -ne 0 -or !(Test-Path $result) -or (Get-Content $result).Count -ne 4) {
        throw "Packaged diagnostic failed ($($process.ExitCode))"
    }
} finally {
    Remove-Item $scratch -Recurse -Force -ErrorAction SilentlyContinue
}
