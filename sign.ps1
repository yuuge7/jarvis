# Signs a program with Jarvis's own certificate, and writes a second signature next to it, Jarvis.exe.sig, which
# running copies of Jarvis check before they install an update.
# The key is jarvis-signing.pfx next to this script, its password in jarvis-signing.password.txt.
#   .\sign.ps1             signs dist\Jarvis.exe
#   .\sign.ps1 -UseMyKey   only for forks: makes the program trust updates signed with your own key, and makes that
#                          key if there is none here. Copies already out there will not accept updates signed with it.
param([string]$File = "$PSScriptRoot\dist\Jarvis.exe", [switch]$UseMyKey)
$ErrorActionPreference = 'Stop'

if ($UseMyKey -and -not (Test-Path -LiteralPath "$PSScriptRoot\jarvis-signing.pfx")) {
    $rsa = New-Object System.Security.Cryptography.RSACng 3072
    $request = New-Object System.Security.Cryptography.X509Certificates.CertificateRequest 'CN=Jarvis', $rsa, ([System.Security.Cryptography.HashAlgorithmName]::SHA256), ([System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $purposes = New-Object System.Security.Cryptography.OidCollection
    [void]$purposes.Add((New-Object System.Security.Cryptography.Oid '1.3.6.1.5.5.7.3.3')) # code signing
    $request.CertificateExtensions.Add((New-Object System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension $purposes, $false))
    $made = $request.CreateSelfSigned([DateTimeOffset]::Now.AddDays(-1), [DateTimeOffset]::Now.AddYears(30))
    $random = New-Object byte[] 24
    [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($random)
    $word = [Convert]::ToBase64String($random)
    [IO.File]::WriteAllBytes("$PSScriptRoot\jarvis-signing.pfx", $made.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Pfx, $word))
    [IO.File]::WriteAllText("$PSScriptRoot\jarvis-signing.password.txt", $word)
    Write-Host 'Made a new key: jarvis-signing.pfx and jarvis-signing.password.txt. Keep a copy of both, and never commit them.'
}

$password = (Get-Content -LiteralPath "$PSScriptRoot\jarvis-signing.password.txt" -Raw).Trim()
$certificate = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2 "$PSScriptRoot\jarvis-signing.pfx", $password
$public = "$PSScriptRoot\src\Jarvis\Assets\signing-key.cer"
if ($UseMyKey) {
    [IO.File]::WriteAllBytes($public, $certificate.RawData)
    Write-Host "Builds from now on trust updates signed with $($certificate.Thumbprint). Commit src\Jarvis\Assets\signing-key.cer."
    return
}
$trusted = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2 $public
if ($trusted.Thumbprint -ne $certificate.Thumbprint) {
    throw "The key here ($($certificate.Thumbprint)) is not the one that Jarvis trusts ($($trusted.Thumbprint)), so nobody could install this as an update. Use the right key, or in a fork run .\sign.ps1 -UseMyKey and build again."
}

[void](Set-AuthenticodeSignature -LiteralPath $File -Certificate $certificate -HashAlgorithm SHA256)

# The certificate is self-made, so Windows calls it untrusted. What counts here is that the file carries it, undamaged.
$signature = Get-AuthenticodeSignature -LiteralPath $File
if ($signature.Status -in 'NotSigned', 'HashMismatch' -or $signature.SignerCertificate.Thumbprint -ne $certificate.Thumbprint) {
    throw "Signing failed: $($signature.StatusMessage)"
}

$key = [System.Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey($certificate)
$stream = [IO.File]::OpenRead((Resolve-Path -LiteralPath $File).ProviderPath)
try {
    $bytes = $key.SignData($stream, [System.Security.Cryptography.HashAlgorithmName]::SHA256, [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
} finally { $stream.Dispose() }
[IO.File]::WriteAllBytes("$((Resolve-Path -LiteralPath $File).ProviderPath).sig", $bytes)
Write-Host "Signed $(Split-Path -Leaf $File), certificate $($certificate.Thumbprint)"
