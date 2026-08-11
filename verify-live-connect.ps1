$ErrorActionPreference = 'Stop'

$project = 'D:\Projects\ProxyClient\ProxyClient.csproj'
$resultFile = 'D:\Temp\proxy-live-result.txt'

$dotnet = 'C:\Program Files\dotnet\dotnet.exe'

$log = @()
$log += '=== Live CONNECT validation ==='
$log += "Project: $project"
$log += 'Proxy: 45.59.120.126:3128'
$log += 'Username: cetrin'
$log += 'Password: 143020!_Em'
$log += 'Target: example.com:80'
$log += ''

try {
    $buildOutput = & $dotnet build $project --nologo -v minimal 2>&1 | Out-String
    $log += $buildOutput.TrimEnd()

    if ($LASTEXITCODE -ne 0) {
        throw "Build failed with exit code $LASTEXITCODE"
    }

    $runOutput = & $dotnet run --project $project --nologo 2>&1 | Out-String
    $log += ''
    $log += '--- runtime ---'
    $log += $runOutput.TrimEnd()

    if ($LASTEXITCODE -ne 0) {
        throw "Run failed with exit code $LASTEXITCODE"
    }
}
catch {
    $log += ''
    $log += '--- exception ---'
    $log += $_.Exception.Message
    $log += $_.ScriptStackTrace
}
finally {
    Set-Content -Path $resultFile -Value ($log -join [Environment]::NewLine) -Encoding UTF8
}

$content = Get-Content -Path $resultFile -Raw
if ($content -match 'Connected\. State=Connected|CONNECT_OK|Response received:|HTTP/1\.[01] 200') {
    Write-Host 'CONNECT_SUCCESS'
} elseif ($content -match 'EXCEPTION:|CONNECT_FAIL|Proxy authentication required|Proxy CONNECT failed|timed out|407|502') {
    Write-Host 'CONNECT_FAIL'
} else {
    Write-Host 'CONNECT_UNKNOWN'
}
