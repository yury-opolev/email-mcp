#Requires -Version 7.6
<#
.SYNOPSIS
    Moves the shared Google OAuth Client ID and Secret to another Windows machine.

.DESCRIPTION
    The server keeps the credentials in ~/.email-mcp/tokens, encrypted with keys that only this
    Windows account can open, so copying that folder to another machine does not work.

    -Export decrypts them and writes a file protected by a passphrase (PBKDF2-SHA256, AES-256-GCM).
    -Import reads that file on the other machine and stores them in the server's own encrypted
    format there. The secret is never printed.

    Account sign-ins are not transferred. After importing, add each account and sign in again.

.PARAMETER Path
    The passphrase-protected file to write or read.

.PARAMETER PublishPath
    The published server, whose libraries are used. Defaults to <repo>\publish.

.PARAMETER StoreRoot
    The server's data directory. Defaults to ~/.email-mcp.

.PARAMETER Passphrase
    The passphrase, at least 12 characters. Asked for when omitted.

.PARAMETER Force
    Overwrite an existing export file, or credentials already stored on this machine.

.EXAMPLE
    pwsh scripts/transfer-credentials.ps1 -Export -Path D:\email-mcp.transfer

.EXAMPLE
    pwsh scripts/transfer-credentials.ps1 -Import -Path D:\email-mcp.transfer
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory, ParameterSetName = 'Export')] [switch] $Export,
    [Parameter(Mandatory, ParameterSetName = 'Import')] [switch] $Import,
    [Parameter(Mandatory)] [string] $Path,
    [string] $PublishPath = (Join-Path (Split-Path -Parent $PSScriptRoot) 'publish'),
    [string] $StoreRoot = (Join-Path ([Environment]::GetFolderPath('UserProfile')) '.email-mcp'),
    [securestring] $Passphrase,
    [switch] $Force
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if (-not $IsWindows) {
    throw 'This script supports Windows only.'
}

$iterations = 600000
$minimumLength = 12
$Path = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path)
$StoreRoot = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($StoreRoot)
$PublishPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($PublishPath)
$credentialsFile = Join-Path $StoreRoot 'tokens\shared--client-credentials.enc'

# Must match AddEmailSecurity and DataProtectionTokenStore in src/EmailMcp.Security.
function New-StoreProtector {
    foreach ($name in 'Microsoft.Extensions.DependencyInjection.Abstractions',
        'Microsoft.Extensions.DependencyInjection',
        'Microsoft.AspNetCore.DataProtection.Abstractions',
        'Microsoft.AspNetCore.DataProtection') {
        $library = Join-Path $PublishPath "$name.dll"
        if (-not (Test-Path -LiteralPath $library)) {
            throw "Missing $library. Build the server first: pwsh scripts/install-local.ps1"
        }
        Add-Type -LiteralPath $library
    }

    $keys = [IO.Directory]::CreateDirectory((Join-Path $StoreRoot 'keys'))
    $services = [Microsoft.Extensions.DependencyInjection.ServiceCollection]::new()
    $builder = [Microsoft.Extensions.DependencyInjection.DataProtectionServiceCollectionExtensions]::AddDataProtection($services)
    $extensions = [Microsoft.AspNetCore.DataProtection.DataProtectionBuilderExtensions]
    $null = $extensions::SetApplicationName($builder, 'EmailMcp')
    $null = $extensions::PersistKeysToFileSystem($builder, $keys)
    $null = $extensions::ProtectKeysWithDpapi($builder, $false)
    $provider = [Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions]::BuildServiceProvider($services)
    $protection = $provider.GetService([Microsoft.AspNetCore.DataProtection.IDataProtectionProvider])
    return $protection.CreateProtector('EmailMcp.TokenStore.v1')
}

function Read-Passphrase([bool] $confirm) {
    if ($Passphrase) {
        $text = ConvertFrom-SecureString $Passphrase -AsPlainText
    }
    else {
        $text = Read-Host 'Passphrase' -MaskInput
        if ($confirm -and $text -cne (Read-Host 'Repeat the passphrase' -MaskInput)) {
            throw 'The passphrases do not match.'
        }
    }
    if ($confirm -and $text.Length -lt $minimumLength) {
        throw "Use a passphrase of at least $minimumLength characters."
    }
    return $text
}

function Get-TransferKey([string] $text, [byte[]] $salt) {
    return [Security.Cryptography.Rfc2898DeriveBytes]::Pbkdf2(
        $text, $salt, $iterations, [Security.Cryptography.HashAlgorithmName]::SHA256, 32)
}

function Assert-Credentials([string] $json) {
    $valid = $false
    try {
        $installed = ($json | ConvertFrom-Json).installed
        $valid = $installed.client_id -and $installed.client_secret
    }
    catch {
        $valid = $false
    }
    if (-not $valid) {
        throw 'The data does not contain a Client ID and Client Secret.'
    }
}

if ($Export) {
    if (-not (Test-Path -LiteralPath $credentialsFile)) {
        throw "No stored credentials at $credentialsFile."
    }
    if ((Test-Path -LiteralPath $Path) -and -not $Force) {
        throw "$Path already exists. Use -Force to overwrite it."
    }

    $protector = New-StoreProtector
    $json = [Microsoft.AspNetCore.DataProtection.DataProtectionCommonExtensions]::Unprotect(
        $protector, [IO.File]::ReadAllText($credentialsFile))
    Assert-Credentials $json

    $salt = [Security.Cryptography.RandomNumberGenerator]::GetBytes(16)
    $nonce = [Security.Cryptography.RandomNumberGenerator]::GetBytes(12)
    $plain = [Text.Encoding]::UTF8.GetBytes($json)
    $cipher = [byte[]]::new($plain.Length)
    $tag = [byte[]]::new(16)
    $aes = [Security.Cryptography.AesGcm]::new((Get-TransferKey (Read-Passphrase $true) $salt), 16)
    try {
        $aes.Encrypt($nonce, $plain, $cipher, $tag)
    }
    finally {
        $aes.Dispose()
    }

    [ordered]@{
        format = 'email-mcp-credentials-v1'
        salt   = [Convert]::ToBase64String($salt)
        nonce  = [Convert]::ToBase64String($nonce)
        tag    = [Convert]::ToBase64String($tag)
        data   = [Convert]::ToBase64String($cipher)
    } | ConvertTo-Json | Set-Content -LiteralPath $Path -Encoding utf8NoBOM

    Write-Host "Wrote $Path" -ForegroundColor Green
    Write-Host 'Keep the passphrase apart from the file, and delete the file after importing it.'
    return
}

if ((Test-Path -LiteralPath $credentialsFile) -and -not $Force) {
    throw 'Credentials are already stored on this machine. Use -Force to replace them.'
}

$transfer = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json
if ($transfer.format -ne 'email-mcp-credentials-v1') {
    throw "$Path is not an email-mcp transfer file."
}

$cipher = [Convert]::FromBase64String($transfer.data)
$plain = [byte[]]::new($cipher.Length)
$key = Get-TransferKey (Read-Passphrase $false) ([Convert]::FromBase64String($transfer.salt))
$aes = [Security.Cryptography.AesGcm]::new($key, 16)
try {
    $aes.Decrypt([Convert]::FromBase64String($transfer.nonce), $cipher, [Convert]::FromBase64String($transfer.tag), $plain)
}
catch {
    throw 'Wrong passphrase, or the file is damaged.'
}
finally {
    $aes.Dispose()
}

$json = [Text.Encoding]::UTF8.GetString($plain)
Assert-Credentials $json
$protector = New-StoreProtector
$protected = [Microsoft.AspNetCore.DataProtection.DataProtectionCommonExtensions]::Protect($protector, $json)
$null = [IO.Directory]::CreateDirectory((Split-Path -Parent $credentialsFile))
[IO.File]::WriteAllText($credentialsFile, $protected)

Write-Host 'Credentials stored.' -ForegroundColor Green
Write-Host "Restart Claude Code, then ask it to add the email account 'default' and check its sign-in."
Write-Host "Delete the transfer file when that works: $Path"
