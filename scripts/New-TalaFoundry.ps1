<#
.SYNOPSIS
Creates the Azure resources Tala needs and prints the values to enter in Tala's Settings.

.DESCRIPTION
With the Azure CLI (az), signed in with `az login`:
- a resource group,
- an Azure AI Foundry resource (kind AIServices, SKU S0) with a custom subdomain. Its key and region serve
  Azure Speech, its endpoint https://<name>.openai.azure.com serves Azure OpenAI,
- a chat deployment for the correction (default gpt-6-luna, deployment type GlobalStandard), using the newest
  model version the region offers.

Existing resources with the same names are reused, so the script can be run again.

At the end it prints the endpoint, key and region. Enter them in Tala's Settings; the script does not touch
any local configuration.

Costs: the Foundry resource itself is free, you pay per use (audio minutes for Speech, tokens for the model).

.EXAMPLE
.\scripts\New-TalaFoundry.ps1
.\scripts\New-TalaFoundry.ps1 -Name my-tala -Location westeurope -DeploymentType DataZoneStandard
#>
param(
    [string]$Subscription,
    [string]$ResourceGroup = "rg-tala",
    # Globally unique; it becomes the subdomain <name>.openai.azure.com. Default: tala-<random>.
    [string]$Name,
    # Speech processes audio in this region; the model must be offered here too.
    [string]$Location = "swedencentral",
    [string]$Model = "gpt-6-luna",
    [string]$DeploymentName,
    # GlobalStandard is cheaper but may run inference outside the region; DataZoneStandard keeps it in the EU data zone.
    [ValidateSet("GlobalStandard", "DataZoneStandard", "Standard")]
    [string]$DeploymentType = "GlobalStandard",
    # In thousands of tokens per minute. Dictation needs very little.
    [int]$Capacity = 50
)

$ErrorActionPreference = "Stop"

# az is a native command: a failure does not throw, so check the exit code and parse JSON output here.
function Invoke-Az {
    param([Parameter(ValueFromRemainingArguments)][string[]]$Arguments)
    # Windows PowerShell 5.1 turns redirected stderr of a native command into a terminating error under "Stop".
    $ErrorActionPreference = "Continue"
    $output = & az @Arguments --only-show-errors --output json 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw "az $($Arguments -join ' ') failed:`n$($output -join "`n")"
    }
    $text = ($output | Where-Object { $_ -is [string] }) -join "`n"
    if ([string]::IsNullOrWhiteSpace($text)) { return $null }
    return $text | ConvertFrom-Json
}

# az ... show returns exit code 3 when the resource does not exist; that is an expected answer, not an error.
function Test-AzResource {
    param([Parameter(ValueFromRemainingArguments)][string[]]$Arguments)
    $ErrorActionPreference = "Continue"
    & az @Arguments --only-show-errors --output none 2>$null
    return $LASTEXITCODE -eq 0
}

if (-not (Get-Command az -ErrorAction SilentlyContinue)) {
    throw "The Azure CLI (az) is not installed: https://learn.microsoft.com/cli/azure/install-azure-cli"
}

if ($Subscription) { Invoke-Az account set --subscription $Subscription | Out-Null }
try {
    $account = Invoke-Az account show
} catch {
    throw "Not signed in to Azure. Run 'az login' first."
}
Write-Host "Subscription: $($account.name) ($($account.id))"

if (-not $Name) {
    $suffix = -join ((97..122) | Get-Random -Count 6 | ForEach-Object { [char]$_ })
    $Name = "tala-$suffix"
}
if (-not $DeploymentName) { $DeploymentName = $Model }

Write-Host "Resource group $ResourceGroup in $Location"
Invoke-Az group create --name $ResourceGroup --location $Location | Out-Null

if (Test-AzResource cognitiveservices account show --name $Name --resource-group $ResourceGroup) {
    Write-Host "Foundry resource $Name exists, reusing it"
} else {
    Write-Host "Creating Foundry resource $Name (AIServices, S0)"
    Invoke-Az cognitiveservices account create --name $Name --resource-group $ResourceGroup --location $Location `
        --kind AIServices --sku S0 --custom-domain $Name --yes | Out-Null
}

if (Test-AzResource cognitiveservices account deployment show --name $Name --resource-group $ResourceGroup --deployment-name $DeploymentName) {
    Write-Host "Deployment $DeploymentName exists, reusing it"
} else {
    # The newest version of the model that offers the requested deployment type in this region.
    $models = Invoke-Az cognitiveservices account list-models --name $Name --resource-group $ResourceGroup
    $candidates = @($models | Where-Object { $_.name -eq $Model -and ($_.skus.name -contains $DeploymentType) } |
        Sort-Object version -Descending)
    if ($candidates.Count -eq 0) {
        $chat = $models | Where-Object { $_.format -eq "OpenAI" -and $_.skus.name -contains $DeploymentType } |
            Select-Object -ExpandProperty name -Unique | Sort-Object
        throw "Model $Model with deployment type $DeploymentType is not offered in $Location. " +
              "Choose another -Location or -Model. Offered here: $($chat -join ', ')"
    }
    $version = $candidates[0].version
    Write-Host "Deploying $Model $version as $DeploymentName ($DeploymentType, capacity $Capacity)"
    Invoke-Az cognitiveservices account deployment create --name $Name --resource-group $ResourceGroup `
        --deployment-name $DeploymentName --model-name $Model --model-version $version --model-format $candidates[0].format `
        --sku-name $DeploymentType --sku-capacity $Capacity | Out-Null
}

$key = (Invoke-Az cognitiveservices account keys list --name $Name --resource-group $ResourceGroup).key1

Write-Host ""
Write-Host "Enter these values in Tala, Settings, Azure connection:"
Write-Host "  Endpoint:      https://$Name.openai.azure.com"
Write-Host "  API key:       $key"
Write-Host "  Speech region: $Location"
if ($DeploymentName -ne "gpt-6-luna") {
    Write-Host "Set Correction.Deployment to `"$DeploymentName`" in settings.json, the app uses gpt-6-luna by default."
}
Write-Host "The key is shown only here; Tala stores it encrypted. Get it again with:"
Write-Host "  az cognitiveservices account keys list --name $Name --resource-group $ResourceGroup"
