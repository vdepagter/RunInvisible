<#
.SYNOPSIS
Builds bin\RunInvisible.exe with the C# compiler that ships with Windows, and optionally code-signs it.

.EXAMPLE
.\build.ps1                 # build only
.\build.ps1 -Sign           # build, Authenticode-sign (SHA-256, RFC 3161 timestamp) and verify

.NOTES
-Sign needs the code-signing certificate in Cert:\CurrentUser\My (pass -Thumbprint, or the only
code-signing certificate there is used) and signtool.exe from the Windows SDK. With a Certum
cloud certificate, SimplySign Desktop must be running and logged in.
#>
[CmdletBinding()]
param(
    [switch]$Sign,
    [string]$Thumbprint,
    [string]$TimestampUrl = 'http://time.certum.pl'
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$src  = Join-Path $root 'src\RunInvisible.cs'
$ico  = Join-Path $root 'src\RunInvisible.ico'
$bin  = Join-Path $root 'bin'
$exe  = Join-Path $bin 'RunInvisible.exe'

$csc = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { $csc = Join-Path $env:SystemRoot 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (-not (Test-Path $csc)) { throw 'csc.exe (.NET Framework 4.x) not found.' }

New-Item -ItemType Directory -Force $bin | Out-Null
& $csc /nologo /target:winexe /optimize+ /platform:anycpu /debug- "/win32icon:$ico" "/out:$exe" $src
if ($LASTEXITCODE -ne 0) { throw "csc failed with exit code $LASTEXITCODE" }
"Built $exe ($((Get-Item $exe).Length) bytes)"

if (-not $Sign) { return }

$signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" -ErrorAction SilentlyContinue |
    Sort-Object { [version]$_.Directory.Parent.Name } | Select-Object -Last 1 -ExpandProperty FullName
if (-not $signtool) { throw 'signtool.exe not found: install the Windows SDK signing tools.' }

if (-not $Thumbprint) {
    $certs = @(Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert | Where-Object { $_.NotAfter -gt (Get-Date) -and $_.HasPrivateKey })
    if ($certs.Count -ne 1) { throw "Found $($certs.Count) usable code-signing certificates; pass -Thumbprint." }
    $Thumbprint = $certs[0].Thumbprint
}

& $signtool sign /sha1 $Thumbprint /fd sha256 /tr $TimestampUrl /td sha256 /d 'RunInvisible' /du 'https://github.com/vdepagter/RunInvisible' $exe
if ($LASTEXITCODE -ne 0) { throw "signtool sign failed with exit code $LASTEXITCODE" }
& $signtool verify /pa /q $exe
if ($LASTEXITCODE -ne 0) { throw "signtool verify failed with exit code $LASTEXITCODE" }

$sig = Get-AuthenticodeSignature $exe
"Signed: $($sig.Status) by $($sig.SignerCertificate.Subject)"
"SHA-256: $((Get-FileHash $exe -Algorithm SHA256).Hash)"
