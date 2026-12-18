<#
.SYNOPSIS
Creates a Pounce account and gives it a role. Use it for the first Owner, and for everyone else until the site can do it.

.DESCRIPTION
Cognito emails the person a temporary password, which lasts 7 days. Running this again for someone who already has an
account only adds the role.

.EXAMPLE
./deploy/add-user.ps1 -Email someone@example.com -Role Owner -AwsProfile developer
#>
[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]
param(
    [Parameter(Mandatory)][ValidatePattern('^[^@\s]+@[^@\s]+\.[^@\s]+$')][string]$Email,
    [Parameter(Mandatory)][ValidateSet('Owner', 'Admin', 'Member')][string]$Role,
    [Parameter(Mandatory)][string]$AwsProfile
)
$ErrorActionPreference = 'Stop'
$aws = @('--region', 'eu-west-2', '--profile', $AwsProfile)

$pool = aws cloudformation describe-stacks --stack-name PounceData --query "Stacks[0].Outputs[?OutputKey=='UserPoolId'].OutputValue" --output text @aws
if ($LASTEXITCODE -ne 0 -or -not $pool -or $pool -eq 'None') { throw "Couldn't find Pounce's accounts. Has it been deployed, and is the AWS profile right?" }

if (-not $PSCmdlet.ShouldProcess($Email, "Create account and email a temporary password, with the $Role role")) { return }

$result = aws cognito-idp admin-create-user --user-pool-id $pool --username $Email --user-attributes "Name=email,Value=$Email" 'Name=email_verified,Value=true' --desired-delivery-mediums EMAIL --output json @aws 2>&1
if ($LASTEXITCODE -eq 0) { Write-Host "Account created. The temporary password is on its way to $Email." }
elseif ("$result" -match 'UsernameExistsException') { Write-Host 'That account already exists, so only the role will be added.' }
else { throw "$result" }

aws cognito-idp admin-add-user-to-group --user-pool-id $pool --username $Email --group-name $Role @aws
if ($LASTEXITCODE -ne 0) { throw "The account exists, but adding the $Role role failed. Run this again." }
Write-Host "$Email is now in the $Role role."
