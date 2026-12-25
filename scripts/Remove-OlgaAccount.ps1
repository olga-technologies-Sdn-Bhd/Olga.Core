#Requires -Version 7.6
# Administrative deletion of one OLGA External ID account. Preview unless -Execute is supplied.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('dev','prod')][string]$Environment,
    [Parameter(Mandatory)][string]$Email,
    [Parameter(Mandatory)][string]$DatabaseUser,
    [guid]$ExpectedObjectId,
    [string]$ExpectedMemberId = '',
    [switch]$Execute,
    [switch]$ReconcileUnmappedEmail
)
$ErrorActionPreference = 'Stop'
$Email = $Email.Trim().ToLowerInvariant()
if ([Net.Mail.MailAddress]::new($Email).Address -cne $Email -or $Email.Contains("'")) { throw 'Invalid email' }
if ($Execute -and !$ExpectedObjectId) { throw 'Preview first and supply -ExpectedObjectId.' }
$Environment = $Environment.ToLowerInvariant()
$tenant, $server, $subscription = if ($Environment -eq 'prod') {
    '26074038-2875-435c-b759-4941d8a799ca','psql-olga-prodmalaysiawest','olga-connect-prd'
} else {
    'd6b05a66-a3b7-442c-b56f-d4d7a9e154ba','psql-olga-devmalaysiaweste','olga-connect-dev'
}
Add-Type -Path "$HOME\.nuget\packages\microsoft.extensions.logging.abstractions\10.0.4\lib\net10.0\Microsoft.Extensions.Logging.Abstractions.dll"
Add-Type -Path "$HOME\.nuget\packages\npgsql\10.0.4\lib\net10.0\Npgsql.dll"
$graphToken = az account get-access-token --tenant $tenant --resource-type ms-graph --query accessToken -o tsv
if (!$graphToken) { throw 'Missing Graph login' }
$headers = @{Authorization="Bearer $graphToken"}
$filter = [uri]::EscapeDataString("mail eq '$Email' or userPrincipalName eq '$Email'")
$url = 'https://graph.microsoft.com/v1.0/users?$select=id,mail,identities,userType&$filter=' + $filter
$result = Invoke-RestMethod $url -Headers $headers
if ($result.value.Count -gt 1 -or $result.'@odata.nextLink') { throw 'Ambiguous directory result' }
$user = $result.value | Select-Object -First 1
# Apple federation uses an opaque subject. Require the stored member binding below.
$appleIssuer = 'https://appleid.apple.com'
$appleLogin = $user.identities | Where-Object {
    $_.signInType -eq 'federated' -and $_.issuer -in $appleIssuer, "$appleIssuer<$tenant>" -and
    ![string]::IsNullOrWhiteSpace($_.issuerAssignedId)
}
$emailLogin = $user.identities | Where-Object {
    $_.issuerAssignedId -eq $Email -and $_.signInType -in 'emailAddress','federated'
}
if ($user -and ($user.mail -ne $Email -or $user.userType -ne 'Member' -or
    (!$emailLogin -and !$appleLogin))) {
    throw 'Directory login identity mismatch'
}
$oid = if ($user) { [guid]$user.id } else { [guid]::Empty }
if ($Execute -and (!$user -or $oid -ne $ExpectedObjectId)) { throw 'Directory target changed or absent' }

# AesIdentityProtector.EmailLookupHash. Never print the key, token or hash.
$secret = az containerapp secret show --subscription $subscription -g "rg-olga-$Environment-malaysiawest" -n "ca-olga-core-api-$Environment" --secret-name identity-protection-master-key --query value -o tsv
if (!$secret) { throw 'Identity key unavailable' }
$key = [Convert]::FromBase64String($secret)
$secret = $null
if ($key.Length -ne 32) { throw 'Unexpected key length' }
$lookup = [Security.Cryptography.HMACSHA256]::HashData($key,[Text.Encoding]::UTF8.GetBytes('olga:identity:lookup:v1'))
[Array]::Clear($key)
$hash = [Convert]::ToHexString([Security.Cryptography.HMACSHA256]::HashData($lookup,[Text.Encoding]::UTF8.GetBytes("EMAIL`n$Email"))).ToLowerInvariant()
[Array]::Clear($lookup)
$token = az account get-access-token --subscription $subscription --resource-type oss-rdbms --query accessToken -o tsv
if (!$token) { throw 'Missing database login' }
$config = [Npgsql.NpgsqlConnectionStringBuilder]::new("Host=$server.postgres.database.azure.com;Database=olga_connect_$Environment;SSL Mode=VerifyFull;Application Name=OLGA administrative deletion")
$config.set_Username($DatabaseUser)
$config.set_Password([string]$token)
$db = [Npgsql.NpgsqlConnection]::new($config.ConnectionString)
try {
    $db.Open()
    $tx = $db.BeginTransaction([Data.IsolationLevel]::Serializable)
    $q = $db.CreateCommand()
    $q.Transaction = $tx
    [void]$q.Parameters.AddWithValue('hash',$hash)
    [void]$q.Parameters.AddWithValue('tenant',[guid]$tenant)
    [void]$q.Parameters.AddWithValue('oid',$oid)
    $q.CommandText = @'
select i.member_id from iam.member_identity i
where i.provider='EMAIL' and i.provider_subject_hash=@hash
'@
    $member = $q.ExecuteScalar()
    $q.CommandText = @'
select count(*) from iam.member_entra_account
where email_hash=@hash or (tenant_id=@tenant and object_id=@oid)
'@
    $links = $q.ExecuteScalar()
    Write-Output "$Environment $Email Entra=$($user.id) member=$member mappings=$links"
    # The member conflict query below also checks all four mapping fields.
    if ($appleLogin -and (!$member -or $links -ne 1)) {
        throw 'Apple federation requires one existing OLGA member and Entra mapping. Verify the link through sign-in.'
    }
    if ($Execute -and [string]$member -cne $ExpectedMemberId) { throw 'Supply the exact previewed -ExpectedMemberId for a database account.' }
    if (!$member) {
        if ($links) { throw 'Historical mapping requires review' }
        if ($Execute) {
            $target = "https://graph.microsoft.com/v1.0/users/$oid"
            $current = Invoke-RestMethod ($target + '?$select=id,mail,identities') -Headers $headers
            if ($current.id -ne $oid -or $current.mail -ne $Email -or $Email -notin $current.identities.issuerAssignedId) { throw 'Identity changed' }
            [void](Invoke-RestMethod $target -Headers $headers -Method Delete)
            Write-Output 'Deleted Entra-only account'
        }
        return
    }
    if (!$user -or $links -gt 1) { throw 'Missing or ambiguous Entra mapping' }
    [void]$q.Parameters.AddWithValue('member',$member)
    $q.CommandText = @'
select count(*) from iam.member m where m.member_id=@member and m.status='ACTIVE'
and (select count(*) from iam.member_identity where member_id=@member and provider='EMAIL')=1
and exists(select 1 from iam.member_identity where member_id=@member and provider='EMAIL' and provider_subject_hash=@hash and status='ACTIVE')
and not exists(select 1 from iam.member_entra_account where (member_id=@member or email_hash=@hash or (tenant_id=@tenant and object_id=@oid))
  and (member_id<>@member or email_hash<>@hash or tenant_id<>@tenant or object_id<>@oid))
and not exists(select 1 from consent.privacy_request where member_id=@member and request_type='DELETE' and status<>'REJECTED')
and not exists(select 1 from event.live_mode_session where member_id=@member and status='ACTIVE')
'@
    if ($q.ExecuteScalar() -ne 1) { throw 'Account, mapping, live session or request conflict' }
    if (!$Execute) { return }
    if (!$links) {
        if (!$ReconcileUnmappedEmail) { throw 'Review the legacy email match before specifying -ReconcileUnmappedEmail' }
        $q.CommandText = 'insert into iam.member_entra_account(member_id,email_hash,tenant_id,object_id) values(@member,@hash,@tenant,@oid)'
        [void]$q.ExecuteNonQuery()
    }
    $q.CommandText = @'
insert into consent.privacy_request(privacy_request_id,member_id,community_id,request_type,status,due_at)
select replace(gen_random_uuid()::text,'-',''),member_id,community_id,'DELETE','PROCESSING',now()+interval '30 days'
from iam.member where member_id=@member returning privacy_request_id
'@
    $request = $q.ExecuteScalar()
    if (!$request) { throw 'No request created' }
    $tx.Commit()
    Write-Output "Queued privacy request $request"
} finally { $db.Dispose() }
