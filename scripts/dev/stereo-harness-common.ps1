function Assert-NoStereoHarnessGame {
    $running = @(Get-CimInstance Win32_Process -Filter "Name='Vintagestory.exe' OR Name='VintagestoryServer.exe' OR Name='dotnet.exe'" |
        Where-Object { $_.Name -ne 'dotnet.exe' -or -not $_.CommandLine -or $_.CommandLine -match '(?i)vintagestory(?:server)?\.dll' })
    if ($running.Count) {
        throw "Vintage Story may already be running (PID $($running.ProcessId -join ', ')); no client launched."
    }
}

function Assert-FreshStereoHarnessOutput([string]$artifacts, [string]$output) {
    if (-not $output.StartsWith(($artifacts + '\'), [StringComparison]::OrdinalIgnoreCase) -or
        (Test-Path -LiteralPath $output)) {
        throw 'OutputDirectory must be a fresh directory beneath this worktree''s artifacts directory.'
    }
    for ($parent = [IO.DirectoryInfo]::new($output).Parent; $parent; $parent = $parent.Parent) {
        if ($parent.Exists -and ($parent.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'OutputDirectory cannot traverse a reparse point.'
        }
    }
}

function Read-StereoHarnessResult([string]$receipt, [string]$scenario) {
    if (-not (Test-Path -LiteralPath $receipt -PathType Leaf)) {
        throw "$scenario result missing: $receipt."
    }
    $result = Get-Content -LiteralPath $receipt -Raw | ConvertFrom-Json
    if ($result.pass -isnot [bool] -or -not $result.pass) {
        throw "$scenario did not pass; see $receipt."
    }
    return $result
}
