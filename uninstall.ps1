param(
    [Parameter(Mandatory = $true)][string] $RuntimeRoot,
    [Parameter(Mandatory = $true)][string] $OriginalExe,
    [Parameter(Mandatory = $true)][ValidateRange(1, 2147483647)][int] $RunnerId,
    [switch] $KeepExe
)

$ErrorActionPreference = 'Stop'

function Assert-Unlinked([IO.FileSystemInfo] $Item) {
    if ($Item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Qwed removal cannot follow linked items.' }
    $folder = if ($Item -is [IO.DirectoryInfo]) { $Item } else { $Item.Directory }
    for (; $folder; $folder = $folder.Parent) {
        if ($folder.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Qwed removal cannot follow linked folders.' }
    }
}

function Assert-RuntimeTree([IO.DirectoryInfo] $Directory) {
    Assert-Unlinked $Directory
    $folders = New-Object 'System.Collections.Generic.Stack[System.IO.DirectoryInfo]'
    $folders.Push($Directory)
    while ($folders.Count) {
        foreach ($entry in (Get-ChildItem -LiteralPath $folders.Pop().FullName -Force)) {
            if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Remove linked items from the private Qwed runtime first.' }
            $entry
            if ($entry.PSIsContainer) { $folders.Push($entry) }
        }
    }
}

try {
    $runtimePath = [IO.Path]::GetFullPath($RuntimeRoot).TrimEnd('\')
    $originalPath = [IO.Path]::GetFullPath($OriginalExe)
    if ($KeepExe -and -not (Test-Path -LiteralPath $runtimePath)) { return }
    $directory = Get-Item -LiteralPath $runtimePath -Force
    $original = Get-Item -LiteralPath $originalPath -Force
    if (-not ($directory -is [IO.DirectoryInfo]) -or -not $directory.Parent -or
        $directory.FullName -ine $runtimePath -or $directory.Name -cnotmatch '\AQwed-[0-9A-Fa-f]{32}\z' -or
        $original.PSIsContainer -or $original.FullName -ine $originalPath -or
        $original.Extension -ine '.exe' -or $originalPath -ieq $runtimePath -or
        $originalPath.StartsWith($runtimePath + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'The Qwed executable and private runtime paths could not be verified.'
    }
    Assert-Unlinked $original
    $null = Assert-RuntimeTree $directory
    $marker = Get-Item -LiteralPath (Join-Path $runtimePath '.qwed-private') -Force
    if ($marker.PSIsContainer -or $marker.Length -gt 128 -or
        [IO.File]::ReadAllText($marker.FullName) -cne 'Qwed private runtime v2') {
        throw 'The private Qwed runtime marker could not be verified.'
    }
    $originalLength = $original.Length
    $originalWriteTime = $original.LastWriteTimeUtc

    $runningQwed = Get-Process -Id $RunnerId -ErrorAction SilentlyContinue
    if ($runningQwed) {
        if ($runningQwed.Path -ine $originalPath) { throw 'The process does not match the original Qwed executable.' }
    }
    $ownerPath = Join-Path $runtimePath '.qwed-owner'
    $helper = [Diagnostics.Process]::GetCurrentProcess()
    [IO.File]::WriteAllText($ownerPath, $helper.Id.ToString([Globalization.CultureInfo]::InvariantCulture) + "`n" +
        $helper.StartTime.ToUniversalTime().Ticks.ToString([Globalization.CultureInfo]::InvariantCulture), [Text.Encoding]::ASCII)
    if ($runningQwed -and -not $runningQwed.WaitForExit(15000)) { throw 'Qwed is still running.' }

    $original = Get-Item -LiteralPath $originalPath -Force
    Assert-Unlinked $original
    if ($original.Length -ne $originalLength -or $original.LastWriteTimeUtc -ne $originalWriteTime) {
        throw 'The original Qwed executable changed while waiting for exit.'
    }
    $entries = @(Assert-RuntimeTree (Get-Item -LiteralPath $runtimePath -Force))
    if ([IO.File]::ReadAllText($marker.FullName) -cne 'Qwed private runtime v2') { throw 'The private Qwed runtime marker changed.' }
    Set-Location -LiteralPath $directory.Parent.FullName
    foreach ($entry in $entries) {
        if (-not $entry.PSIsContainer -and $entry.FullName -ine $marker.FullName -and $entry.FullName -ine $ownerPath) {
            Remove-Item -LiteralPath $entry.FullName -Force
        }
    }
    foreach ($entry in ($entries | Where-Object { $_.PSIsContainer } | Sort-Object { $_.FullName.Length } -Descending)) {
        [IO.Directory]::Delete($entry.FullName)
    }
    if (-not $KeepExe) {
        $original = Get-Item -LiteralPath $originalPath -Force
        Assert-Unlinked $original
        if ($original.Length -ne $originalLength -or $original.LastWriteTimeUtc -ne $originalWriteTime) {
            throw 'The original Qwed executable changed during removal.'
        }
        Remove-Item -LiteralPath $originalPath -Force
    }
    Remove-Item -LiteralPath $ownerPath -Force
    Remove-Item -LiteralPath $marker.FullName -Force
    [IO.Directory]::Delete($runtimePath)
}
catch {
    Add-Type -AssemblyName System.Windows.Forms
    [void][Windows.Forms.MessageBox]::Show($_.Exception.Message, 'Qwed removal failed')
    exit 1
}
