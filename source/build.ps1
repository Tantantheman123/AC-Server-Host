# Builds AC Server Host with the compiler that ships with Windows.
#   build.ps1 -Out <folder>          builds "AC Server Host.exe"
#   build.ps1 -Out <folder> -Test    builds the self-test instead
param([Parameter(Mandatory)][string]$Out, [switch]$Test)
$ErrorActionPreference = 'Stop'
$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
New-Item -ItemType Directory -Force $Out | Out-Null
$refs = "$fw\WPF\PresentationFramework.dll", "$fw\WPF\PresentationCore.dll", "$fw\WPF\WindowsBase.dll",
        "$fw\System.Xaml.dll", "$fw\System.Web.Extensions.dll", "$fw\Microsoft.CSharp.dll", "$fw\System.Core.dll",
        "$fw\System.IO.Compression.dll", "$fw\System.IO.Compression.FileSystem.dll", "$fw\Microsoft.VisualBasic.dll" | ForEach-Object { "/r:$_" }
$files = "$PSScriptRoot\Core.cs", "$PSScriptRoot\Mods.cs", "$PSScriptRoot\Friends.cs", "$PSScriptRoot\Motion.cs", "$PSScriptRoot\Terms.cs", "$PSScriptRoot\Share.cs", "$PSScriptRoot\Update.cs", "$PSScriptRoot\Voice.cs", "$PSScriptRoot\VoiceUi.cs", "$PSScriptRoot\Overlay.cs", "$PSScriptRoot\App.cs"
if ($Test) { $kind = '/target:exe', '/main:AcHost.TestProgram', "/out:$Out\SelfTest.exe"; $files += "$PSScriptRoot\Test.cs" }
else { $kind = '/target:winexe', '/main:AcHost.Program', "/out:$Out\AC Server Host.exe" }
& "$fw\csc.exe" /nologo /platform:x64 /optimize+ "/win32icon:$PSScriptRoot\app.ico" @kind @refs "/res:$PSScriptRoot\Window.xaml,Window.xaml" "/res:$PSScriptRoot\game\manifest.ini,game.manifest.ini" "/res:$PSScriptRoot\game\ACServerHost.lua,game.ACServerHost.lua" @files
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
if (-not $Test) {
  # Sign the release, so friends' apps accept it as an update. The key is locked to the maker's Windows account.
  $kf = "$env:USERPROFILE\.ac-server-host\update-signing-key.bin"
  if (-not (Test-Path $kf)) { Write-Warning 'No signing key: this build cannot be sent to friends as an update.'; return }
  Add-Type -AssemblyName System.Security
  $c = New-Object Security.Cryptography.CspParameters 24; $c.Flags = [Security.Cryptography.CspProviderFlags]::CreateEphemeralKey
  $r = New-Object Security.Cryptography.RSACryptoServiceProvider $c
  $r.FromXmlString([Text.Encoding]::UTF8.GetString([Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($kf), $null, 'CurrentUser')))
  $f = "$Out\AC Server Host.exe"; $b = [IO.File]::ReadAllBytes($f)
  $sig = $r.SignHash([Security.Cryptography.SHA256]::Create().ComputeHash($b), [Security.Cryptography.CryptoConfig]::MapNameToOID('SHA256'))
  [IO.File]::WriteAllBytes($f, $b + $sig + [Text.Encoding]::ASCII.GetBytes('ACHSIG01'))
}
