#Requires -Version 7.0
<#
.SYNOPSIS
Preview or permanently delete one dev member and their dependent rows/blob files.
.DESCRIPTION
Requires psql, Azure CLI, an existing Azure login, and private dev database access.
Use PGUSER and PGPASSFILE (or an existing PostgreSQL credential setup).
Stop ALL dev writers, including Core API/worker, NLP, and queue consumers, before
execution. Keep them stopped if a failure occurs. Blob deletion cannot roll back.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9_-]{1,64}$')][string]$MemberId,
    [string]$SubscriptionId = $env:AZURE_SUBSCRIPTION_ID,
    [ValidatePattern('^[a-z0-9]{3,24}$')][string]$StorageAccountName,
    [string]$PendingProfileContainer = 'pending-profile-images',
    [string]$ProfileContainer = 'profile-images',
    [switch]$Execute,
    [switch]$ServicesStopped
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($Execute -and -not $ServicesStopped) {
    throw 'Stop all dev writers first, then specify -ServicesStopped.'
}
foreach ($tool in @('psql', 'az')) { Get-Command $tool -ErrorAction Stop | Out-Null }

# Use the existing Azure login when no deployment subscription was supplied.
if ([string]::IsNullOrWhiteSpace($SubscriptionId)) {
    $subscription = & az account show --query id --output tsv --only-show-errors
    if ($LASTEXITCODE -ne 0 -or -not $subscription) { throw 'An existing Azure login is required.' }
    $SubscriptionId = ($subscription -join '').Trim()
}

function Invoke-AzureJson([string[]]$Arguments) {
    $result = & az @Arguments --subscription $SubscriptionId --only-show-errors --output json
    if ($LASTEXITCODE -ne 0) { throw 'Azure command failed; database deletion has not completed.' }
    if ($result) { return ($result -join "`n" | ConvertFrom-Json) }
}

function Invoke-Database([bool]$Apply) {
    $applyValue = if ($Apply) { 'true' } else { 'false' }
    $result = & psql -X -q -A -t `
        --host psql-olga-devmalaysiaweste.postgres.database.azure.com `
        --dbname olga_connect_dev --set ON_ERROR_STOP=1 `
        --set "member_id=$MemberId" --set "apply=$applyValue" `
        --file (Join-Path $PSScriptRoot 'delete-dev-account.sql')
    if ($LASTEXITCODE -ne 0) { throw 'Database operation failed; its transaction was rolled back. Review any earlier blob deletions before restarting services.' }
    return ($result -join "`n" | ConvertFrom-Json)
}

# Discover the deployed dev storage endpoint rather than guessing an account name.
if ([string]::IsNullOrWhiteSpace($StorageAccountName)) {
    $endpoint = Invoke-AzureJson @('containerapp', 'show', '--name', 'ca-olga-core-api-dev',
        '--resource-group', 'rg-olga-dev-malaysiawest', '--query',
        "properties.template.containers[0].env[?name=='Storage__BlobServiceEndpoint'].value | [0]")
    $accounts = @(Invoke-AzureJson @('storage', 'account', 'list',
        '--resource-group', 'rg-olga-dev-malaysiawest', '--query',
        '[].{name:name,endpoint:primaryEndpoints.blob}'))
    if ($endpoint) {
        $accounts = @($accounts | Where-Object { $_.endpoint.TrimEnd('/') -eq $endpoint.TrimEnd('/') })
    }
    if ($accounts.Count -ne 1) {
        throw 'Cannot identify one dev storage account. Supply -StorageAccountName explicitly.'
    }
    $StorageAccountName = $accounts[0].name
}
# Validate explicit overrides against the known dev resource group as well.
$account = Invoke-AzureJson @('storage', 'account', 'show', '--name', $StorageAccountName,
    '--resource-group', 'rg-olga-dev-malaysiawest')
if ($account.primaryEndpoints.blob -ne "https://$StorageAccountName.blob.core.windows.net/") {
    throw 'Unexpected storage endpoint.'
}
Write-Host "Dev subscription: $SubscriptionId; storage: $StorageAccountName; database: olga_connect_dev"
if ($env:PGSSLMODE -and $env:PGSSLMODE -ne 'verify-full') {
    throw 'PGSSLMODE must be verify-full (configure PGSSLROOTCERT if needed).'
}
$previousSslMode = $env:PGSSLMODE
try {
    $env:PGSSLMODE = 'verify-full'
    $plan = Invoke-Database $false
    Write-Host ($plan.rows | ConvertTo-Json)

    # Include every planned file asset (also peer files in removed conversations),
    # and unreferenced profile derivatives under the member's exact prefix.
    $targets = [System.Collections.Generic.Dictionary[string, object]]::new([StringComparer]::Ordinal)
    foreach ($blob in $plan.blobs) {
        $targets["$($blob.container)/$($blob.name)"] = $blob
    }
    $prefix = "members/$MemberId/"
    foreach ($container in @($PendingProfileContainer, $ProfileContainer) | Select-Object -Unique) {
        $items = @(Invoke-AzureJson @('storage', 'blob', 'list', '--account-name', $StorageAccountName,
            '--auth-mode', 'login', '--container-name', $container, '--prefix', $prefix, '--include', 'v'))
        foreach ($item in $items) {
            $targets["$container/$($item.name)"] = [pscustomobject]@{ container = $container; name = $item.name }
        }
    }
    Write-Host "Member: $MemberId; blob paths: $($targets.Count); execute: $Execute"
    if (-not $Execute) {
        Write-Host 'Preview only. Stop all writers, then rerun with -Execute -ServicesStopped.'
        return
    }

    foreach ($blob in $targets.Values) {
        # Prefix listing is filtered to exact names, so similarly named files survive.
        $items = @(Invoke-AzureJson @('storage', 'blob', 'list', '--account-name', $StorageAccountName,
            '--auth-mode', 'login', '--container-name', $blob.container, '--prefix', $blob.name, '--include', 'v'))
        foreach ($item in $items) {
            if ($item.name -cne $blob.name -or -not $item.versionId) { continue }
            $null = Invoke-AzureJson @('storage', 'blob', 'delete', '--account-name', $StorageAccountName,
                '--auth-mode', 'login', '--container-name', $blob.container, '--name', $blob.name,
                '--version-id', $item.versionId, '--delete-snapshots', 'include')
        }
        $exists = Invoke-AzureJson @('storage', 'blob', 'exists', '--account-name', $StorageAccountName,
            '--auth-mode', 'login', '--container-name', $blob.container, '--name', $blob.name)
        if ($exists.exists) {
            $null = Invoke-AzureJson @('storage', 'blob', 'delete', '--account-name', $StorageAccountName,
                '--auth-mode', 'login', '--container-name', $blob.container, '--name', $blob.name,
                '--delete-snapshots', 'include')
        }
        $remaining = @(Invoke-AzureJson @('storage', 'blob', 'list', '--account-name', $StorageAccountName,
            '--auth-mode', 'login', '--container-name', $blob.container, '--prefix', $blob.name, '--include', 'v') |
            Where-Object { $_.name -ceq $blob.name })
        if ($remaining.Count -gt 0) { throw 'Live blob versions remain; database rows have been retained.' }
    }
    $null = Invoke-Database $true
    Write-Host 'Deleted member and planned database rows; deleted live blob files, snapshots and versions.'
    Write-Host 'Azure soft-delete retention, backups, external identities and already-published queue messages are separate; see scripts/README.md.'
}
finally {
    $env:PGSSLMODE = $previousSslMode
}
