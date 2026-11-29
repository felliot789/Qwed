$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$build = Join-Path $PSScriptRoot '.qwed-build'
$assets = Join-Path $PSScriptRoot 'assets'
$destination = Join-Path $PSScriptRoot 'dist\Qwed.exe'
[void][IO.Directory]::CreateDirectory($build)

$weights = @{
    'model.gguf' = '00FE7986FF5F6B463E62455821146049DB6F9313603938A70800D1FB69EF11A4'
    'mmproj.gguf' = 'CD88EDCF8D031894960BB0C9C5B9B7E1FEA6EBEE02B9F7CE925A00D12891F864'
}
foreach ($name in $weights.Keys) {
    $path = Join-Path $assets ('runtime\models\' + $name)
    if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $weights[$name]) {
        throw ('The bundled model file failed verification: ' + $name)
    }
}
foreach ($name in @('llama-server.exe', 'llama-server-impl.dll', 'llama.dll', 'mtmd.dll',
    'ggml.dll', 'ggml-base.dll', 'ggml-cpu-x64.dll', 'vcruntime140.dll', 'vcruntime140_1.dll', 'msvcp140.dll')) {
    if (-not (Test-Path -LiteralPath (Join-Path $assets ('runtime\llama\' + $name)))) {
        throw ('The bundled runtime is missing ' + $name)
    }
}

& $compiler /nologo /warnaserror /codepage:65001 /target:exe /platform:x64 "/out:$build\LocalQwenChecks.exe" /r:System.Web.Extensions.dll .\LocalQwen.cs .\tests\LocalQwenChecks.cs
if ($LASTEXITCODE) { throw 'Model checks did not compile.' }
& "$build\LocalQwenChecks.exe"
if ($LASTEXITCODE) { throw 'Model checks failed.' }
& $compiler /nologo /warnaserror /codepage:65001 /target:exe /platform:x64 "/out:$build\DesktopChecks.exe" /r:System.Drawing.dll /r:System.Windows.Forms.dll .\DesktopUI.cs .\tests\DesktopChecks.cs
if ($LASTEXITCODE) { throw 'Desktop checks did not compile.' }
& "$build\DesktopChecks.exe"
if ($LASTEXITCODE) { throw 'Desktop checks failed.' }
& $compiler /nologo /warnaserror /codepage:65001 /target:exe /platform:x64 "/out:$build\BundleChecks.exe" /r:System.Web.Extensions.dll .\PortableBundle.cs .\tests\BundleChecks.cs
if ($LASTEXITCODE) { throw 'Bundle checks did not compile.' }
& "$build\BundleChecks.exe"
if ($LASTEXITCODE) { throw 'Bundle checks failed.' }
& $compiler /nologo /warnaserror /codepage:65001 /target:exe /platform:x64 /main:Qwed.Tests.RunnerChecks "/out:$build\RunnerChecks.exe" /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll .\Program.cs .\DesktopUI.cs .\LocalQwen.cs .\PortableBundle.cs .\tests\RunnerChecks.cs
if ($LASTEXITCODE) { throw 'Runner checks did not compile.' }
& "$build\RunnerChecks.exe"
if ($LASTEXITCODE) { throw 'Runner checks failed.' }
& $compiler /nologo /warnaserror /codepage:65001 /target:exe /platform:x64 "/out:$build\SingleRemovalChecks.exe" .\tests\SingleRemovalChecks.cs
if ($LASTEXITCODE) { throw 'Removal launcher checks did not compile.' }
& "$build\SingleRemovalChecks.exe"
if ($LASTEXITCODE) { throw 'Removal launcher checks failed.' }
& $compiler /nologo /warnaserror /codepage:65001 /target:exe /platform:x64 "/out:$build\LiveQwenChecks.exe" /r:System.Drawing.dll /r:System.Web.Extensions.dll .\LocalQwen.cs .\tests\LiveQwenChecks.cs
if ($LASTEXITCODE) { throw 'Live model checks did not compile.' }
& $compiler /nologo /warnaserror /codepage:65001 /target:exe /platform:x64 "/out:$build\StandaloneChecks.exe" /r:System.Drawing.dll /r:System.Web.Extensions.dll .\LocalQwen.cs .\tests\StandaloneChecks.cs
if ($LASTEXITCODE) { throw 'Standalone checks did not compile.' }

& $compiler /nologo /warnaserror /codepage:65001 /target:winexe /platform:x64 "/out:$build\Qwed-core.exe" /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll .\Program.cs .\DesktopUI.cs .\LocalQwen.cs .\PortableBundle.cs
if ($LASTEXITCODE) { throw 'Qwed did not compile.' }
& $compiler /nologo /warnaserror /codepage:65001 /target:exe /platform:x64 "/out:$build\Pack.exe" /r:System.Web.Extensions.dll .\PortableBundle.cs .\Pack.cs
if ($LASTEXITCODE) { throw 'Bundle packer did not compile.' }
Copy-Item -LiteralPath './uninstall.ps1', './README.md' -Destination $assets
& "$build\Pack.exe" "$build\Qwed-core.exe" $destination $assets
if ($LASTEXITCODE) { throw 'Single-file packaging failed.' }
