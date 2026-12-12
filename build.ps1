$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$taskCompiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$taskReferences = @('/r:System.Web.Extensions.dll','/r:System.IO.Compression.dll','/r:System.IO.Compression.FileSystem.dll')
New-Item -ItemType Directory -Path 'bin' -Force | Out-Null
& $taskCompiler /nologo /target:exe /platform:anycpu /optimize+ /out:bin\DotaFixPublisher.exe /main:DotaFix.Publisher @taskReferences Updater.cs Publisher.cs
if ($LASTEXITCODE -ne 0) { throw 'Publisher compilation failed' }
& .\bin\DotaFixPublisher.exe init-key public-key.xml
if ($LASTEXITCODE -ne 0) { throw 'Signing key initialization failed' }
& $taskCompiler /nologo /target:winexe /platform:anycpu /optimize+ /out:bin\DotaFixLoader.exe /main:DotaFix.Program /win32manifest:app.manifest /resource:public-key.xml,DotaFix.PublicKey /r:System.Windows.Forms.dll /r:System.Drawing.dll @taskReferences Updater.cs Program.cs
if ($LASTEXITCODE -ne 0) { throw 'Loader compilation failed' }
& $taskCompiler /nologo /target:exe /platform:anycpu /optimize+ /out:bin\DotaFixTests.exe /main:DotaFix.Tests @taskReferences Updater.cs Tests.cs
if ($LASTEXITCODE -ne 0) { throw 'Test compilation failed' }
& .\bin\DotaFixTests.exe
if ($LASTEXITCODE -ne 0) { throw 'Tests failed' }
& $taskCompiler /nologo /target:exe /platform:anycpu /optimize+ /out:bin\DotaFixReleaseCheck.exe /main:DotaFix.ReleaseCheck @taskReferences Updater.cs ReleaseCheck.cs
if ($LASTEXITCODE -ne 0) { throw 'Release check compilation failed' }
$taskGuiCheck = Start-Process -FilePath (Join-Path $PSScriptRoot 'bin\DotaFixLoader.exe') -ArgumentList '--self-check' -WindowStyle Hidden -PassThru -Wait
if ($taskGuiCheck.ExitCode -ne 0) { throw 'GUI construction self-check failed' }
& $taskCompiler /nologo /target:exe /platform:anycpu /optimize+ /out:bin\DotaFixNetworkCheck.exe /main:DotaFix.NetworkCheck @taskReferences Updater.cs NetworkCheck.cs
if ($LASTEXITCODE -ne 0) { throw 'Network check compilation failed' }
