<#
.SYNOPSIS
    Starts or stops the GreenMail IMAPS/SMTP test server for email intake tests. DEVELOPMENT AND TESTS ONLY.
.DESCRIPTION
    File: email-test-server.ps1 (build-email-intake; threat model EI-C08, EI-C09, Q2). Runs the greenmail/standalone container named
    email-intake-greenmail bound to 127.0.0.1 only: SMTP on 6825 and IMAPS (implicit TLS) on 6893. No plaintext IMAP port is published (EI-C09).
    On first start a self-signed certificate (RSA 2048, CN=localhost, SAN localhost and 127.0.0.1) is generated with .NET (CertificateRequest) into
    scripts/.email-test-server/ (git-ignored; no key material is ever committed) as a PKCS#12 file with a random password, and mounted into the
    container. The script prints the SHA-256 of the certificate's SubjectPublicKeyInfo: put it in EmailIntake:Development:PinnedSpkiSha256 of a
    Development Runner to poll the test server (the pin is honoured only in Development and only for a loopback server).
    Test user: intake@test.local with a generated password stored next to the certificate (password.txt). The tests in
    tests/AgentPlatform.EmailIntake.Tests start their own container through the same image and ports when this one is not running.
.PARAMETER Action
    start (default), stop, or status.
.PARAMETER Regenerate
    Generate a new certificate and password even when they exist.
.EXAMPLE
    scripts\email-test-server.ps1
.EXAMPLE
    scripts\email-test-server.ps1 -Action stop
#>
[CmdletBinding()]
param(
    [ValidateSet('start', 'stop', 'status')][string]$Action = 'start',
    [switch]$Regenerate
)

# Native docker calls report through $LASTEXITCODE; 'Continue' keeps Windows PowerShell 5.1 from turning their stderr into terminating errors.
$ErrorActionPreference = 'Continue'
$ContainerName = 'email-intake-greenmail'
$Image = 'greenmail/standalone:2.1.15'
$SmtpPort = 6825
$ImapsPort = 6893
$StateDir = Join-Path $PSScriptRoot '.email-test-server'

# Reads the SubjectPublicKeyInfo DER element out of a certificate's DER bytes and returns its SHA-256 in lower-case hex.
# Steps: walk Certificate -> TBSCertificate; skip the optional [0] version, serial, signature algorithm, issuer, validity and subject;
# the next element is SubjectPublicKeyInfo; hash its full encoding (tag, length and content).
function Get-SpkiSha256 {
    param([byte[]]$Der)
    function Read-Element([byte[]]$b, [int]$at) {
        $len = [int]$b[$at + 1]
        $hdr = 2
        if ($len -band 0x80) {
            $n = $len -band 0x7F
            $len = 0
            for ($i = 0; $i -lt $n; $i++) { $len = ($len -shl 8) + $b[$at + 2 + $i] }
            $hdr = 2 + $n
        }
        return @{ Start = $at; Header = $hdr; Length = $len; End = $at + $hdr + $len }
    }
    $cert = Read-Element $Der 0
    $tbs = Read-Element $Der ($cert.Start + $cert.Header)
    $pos = $tbs.Start + $tbs.Header
    if ($Der[$pos] -eq 0xA0) { $pos = (Read-Element $Der $pos).End }
    for ($k = 0; $k -lt 5; $k++) { $pos = (Read-Element $Der $pos).End }
    $spki = Read-Element $Der $pos
    $bytes = New-Object byte[] ($spki.End - $spki.Start)
    [Array]::Copy($Der, $spki.Start, $bytes, 0, $bytes.Length)
    $sha = [System.Security.Cryptography.SHA256]::Create()
    return (($sha.ComputeHash($bytes) | ForEach-Object { $_.ToString('x2') }) -join '')
}

# Generates the certificate (PKCS#12) and the test user's password into the git-ignored state folder.
# Steps: random passwords from a cryptographic generator; RSA 2048 key; self-signed certificate valid 1 year with SAN localhost/127.0.0.1;
# export PFX with the keystore password; write pin.txt, password.txt and keystore-password.txt.
function New-TestServerMaterial {
    New-Item -ItemType Directory -Force $StateDir | Out-Null
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    $buf = New-Object byte[] 18
    $rng.GetBytes($buf); $keystorePassword = [Convert]::ToBase64String($buf) -replace '[+/=]', 'x'
    $rng.GetBytes($buf); $userPassword = 'Gm-' + ([Convert]::ToBase64String($buf) -replace '[+/=]', 'x')
    $rsa = [System.Security.Cryptography.RSA]::Create(2048)
    $req = New-Object System.Security.Cryptography.X509Certificates.CertificateRequest('CN=localhost', $rsa, [System.Security.Cryptography.HashAlgorithmName]::SHA256, [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $san = New-Object System.Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder
    $san.AddDnsName('localhost'); $san.AddIpAddress([System.Net.IPAddress]::Loopback)
    $req.CertificateExtensions.Add($san.Build())
    $cert = $req.CreateSelfSigned([DateTimeOffset]::UtcNow.AddDays(-1), [DateTimeOffset]::UtcNow.AddYears(1))
    [IO.File]::WriteAllBytes((Join-Path $StateDir 'greenmail.p12'), $cert.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Pfx, $keystorePassword))
    Set-Content -Path (Join-Path $StateDir 'keystore-password.txt') -Value $keystorePassword -Encoding ascii -NoNewline
    Set-Content -Path (Join-Path $StateDir 'password.txt') -Value $userPassword -Encoding ascii -NoNewline
    Set-Content -Path (Join-Path $StateDir 'pin.txt') -Value (Get-SpkiSha256 $cert.RawData) -Encoding ascii -NoNewline
}

docker info --format '{{.ServerVersion}}' *> $null
if ($LASTEXITCODE -ne 0) { throw 'Docker is not running. Start Docker Desktop and try again.' }

switch ($Action) {
    'stop' {
        if (docker ps -a -q --filter "name=^$ContainerName$") { docker rm -f $ContainerName | Out-Null }
        Write-Host "Stopped $ContainerName (if it was running)."
    }
    'status' {
        docker ps --filter "name=^$ContainerName$" --format '{{.Names}} {{.Status}} {{.Ports}}'
    }
    'start' {
        if ($Regenerate -or -not (Test-Path (Join-Path $StateDir 'greenmail.p12'))) { New-TestServerMaterial }
        $keystorePassword = Get-Content (Join-Path $StateDir 'keystore-password.txt') -Raw
        $userPassword = Get-Content (Join-Path $StateDir 'password.txt') -Raw
        if (docker ps -a -q --filter "name=^$ContainerName$") { docker rm -f $ContainerName | Out-Null }
        $opts = "-Dgreenmail.setup.test.smtp -Dgreenmail.setup.test.imaps -Dgreenmail.hostname=0.0.0.0 -Dgreenmail.users=intake:$userPassword@test.local " +
                "-Dgreenmail.users.login=email -Dgreenmail.tls.keystore.file=/certs/greenmail.p12 -Dgreenmail.tls.keystore.password=$keystorePassword"
        docker run -d --name $ContainerName -e "GREENMAIL_OPTS=$opts" -p "127.0.0.1:${SmtpPort}:3025" -p "127.0.0.1:${ImapsPort}:3993" `
            -v "${StateDir}:/certs:ro" $Image | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "docker run failed for $ContainerName." }
        Write-Host "GreenMail started: SMTP 127.0.0.1:$SmtpPort, IMAPS 127.0.0.1:$ImapsPort, user intake@test.local (password in $StateDir\password.txt)."
        Write-Host ("Development pin (EmailIntake:Development:PinnedSpkiSha256): " + (Get-Content (Join-Path $StateDir 'pin.txt') -Raw))
    }
}
