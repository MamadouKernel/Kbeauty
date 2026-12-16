# Prepares this computer to run Keke Beauty with a local PostgreSQL (with PostGIS), without Docker. Run once, from the repository root:
#   powershell -ExecutionPolicy Bypass -File scripts\setup-local.ps1
# psql asks for the password of the "postgres" user itself. The settings go to the .NET user secrets of the API: private to this Windows
# account, outside the repository, read by Visual Studio and "dotnet run" alike. Running it again is safe: the data is kept.
param([int]$Port = 5432, [string]$PhotosFolder = "$env:LOCALAPPDATA\KekeBeauty\files")
$ErrorActionPreference = 'Stop'
$repository = Split-Path $PSScriptRoot
$api = Join-Path $repository 'src\backend\src\KekeBeauty.Api'

$bin = Get-ChildItem 'C:\Program Files\PostgreSQL\*\bin\psql.exe' -ErrorAction SilentlyContinue |
    Sort-Object { [int]$_.Directory.Parent.Name } -Descending | Select-Object -First 1 -ExpandProperty DirectoryName
if (-not $bin) { throw 'PostgreSQL is not installed in C:\Program Files\PostgreSQL.' }

function New-Secret([int]$Bytes) {
    $buffer = New-Object byte[] $Bytes
    $random = [Security.Cryptography.RandomNumberGenerator]::Create()
    try { $random.GetBytes($buffer) } finally { $random.Dispose() }
    [Convert]::ToBase64String($buffer)
}

$password = (New-Secret 24) -replace '[^A-Za-z0-9]', ''
$sql = Join-Path $env:TEMP 'keke-setup.sql'
@'
\set ON_ERROR_STOP on
\getenv password KEKE_DB_PASSWORD
SELECT 'CREATE ROLE keke LOGIN' WHERE NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'keke') \gexec
ALTER ROLE keke PASSWORD :'password';
SELECT 'CREATE DATABASE kekebeauty OWNER keke' WHERE NOT EXISTS (SELECT FROM pg_database WHERE datname = 'kekebeauty') \gexec
\connect kekebeauty
CREATE EXTENSION IF NOT EXISTS postgis;
CREATE EXTENSION IF NOT EXISTS btree_gist;
CREATE EXTENSION IF NOT EXISTS citext;
CREATE EXTENSION IF NOT EXISTS pg_trgm;
CREATE EXTENSION IF NOT EXISTS unaccent;
SELECT 'PostGIS ' || postgis_lib_version() AS ok;
'@ | Set-Content -Path $sql -Encoding Ascii
$env:KEKE_DB_PASSWORD = $password
try {
    Write-Host 'Mot de passe de l''utilisateur postgres (rien ne s''affiche pendant la saisie) :' -ForegroundColor Yellow
    & "$bin\psql.exe" -h localhost -p $Port -U postgres -d postgres -X -q -f $sql
    if ($LASTEXITCODE -ne 0) { throw 'The database was not prepared: see the message above.' }
}
finally {
    Remove-Item Env:\KEKE_DB_PASSWORD, $sql -ErrorAction SilentlyContinue
}

New-Item -ItemType Directory -Force $PhotosFolder | Out-Null
$settings = @{
    'ConnectionStrings:Default' = "Host=localhost;Port=$Port;Database=kekebeauty;Username=keke;Password=$password"
    'Storage:Provider'          = 'Disk'
    'Storage:Path'              = $PhotosFolder
    'Backups:PgDumpPath'        = "$bin\pg_dump.exe"
}
# Kept once created: another signing key signs everybody out, another encryption key makes every authenticator unusable.
$existing = (& dotnet user-secrets list --project $api) -join "`n"
if ($existing -notmatch '(?m)^Jwt:SigningKey =') { $settings['Jwt:SigningKey'] = New-Secret 48 }
if ($existing -notmatch '(?m)^DataProtection:KeyEncryptionKey =') { $settings['DataProtection:KeyEncryptionKey'] = New-Secret 32 }
$settings | ConvertTo-Json | & dotnet user-secrets set --project $api | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'The settings were not saved.' }
Write-Host 'PRET. Lancez start-local.cmd' -ForegroundColor Green
