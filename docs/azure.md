# Azure setup

Which resource Tala needs depends on AI correction:

| Use | Minimum resource |
|---|---|
| Transcription only (AI correction off) | a Foundry resource or an Azure AI services multi-service resource (a single-service Speech resource works too) |
| Transcription with AI correction | a Foundry resource (kind `AIServices`), which also holds the model deployment |

Tala uses one key for both services, so with correction one Foundry resource serves everything:

| What | Used for | Where Tala reads it |
|---|---|---|
| Foundry resource, kind `AIServices`, SKU `S0`, with a custom subdomain | Azure Speech (transcription) and Azure OpenAI (correction) | |
| Key (key 1 or key 2) | both services | API key in Settings |
| Region of the resource | Azure Speech; the audio is processed there | Speech region in Settings |
| Endpoint `https://<name>.openai.azure.com` | Azure OpenAI (correction) only | Azure OpenAI endpoint (correction) in Settings |
| Chat model deployment, default name `gpt-6-luna` | correction of the transcript | `Correction.Deployment` in `settings.json` |

No separate Speech resource is needed, and no Foundry project: the resource alone is enough. Without a model deployment, turn AI correction off (tray menu or Settings); Tala then pastes the raw transcript and needs only the key and region, not the endpoint.

## With the script

Requires the [Azure CLI](https://learn.microsoft.com/cli/azure/install-azure-cli) and a signed-in account (`az login`) with rights to create resources in the subscription.

```powershell
.\scripts\New-TalaFoundry.ps1
```

It creates the resource group `rg-tala`, a Foundry resource `tala-<random>` in Sweden Central and a `gpt-6-luna` deployment (the newest model version offered there), then prints the endpoint, key and region. Enter them in Tala's Settings and press **Save**. The script changes nothing on your computer.

Running it again reuses what exists. Useful parameters:

| Parameter | Default | Meaning |
|---|---|---|
| `-Subscription` | current `az` subscription | subscription name or id |
| `-ResourceGroup` | `rg-tala` | created if missing |
| `-Name` | `tala-<random>` | globally unique, becomes the subdomain |
| `-Location` | `swedencentral` | must offer Speech and the model |
| `-Model`, `-DeploymentName` | `gpt-6-luna` | another chat model or deployment name |
| `-DeploymentType` | `GlobalStandard` | `DataZoneStandard` keeps inference in the EU data zone, at a higher price |
| `-Capacity` | `50` | rate limit in thousands of tokens per minute |

If the model is not offered in the region, the script stops and lists the chat models that are.

## In the Azure portal

1. Create a **Foundry** resource (Azure AI services, kind AIServices) in a region with Azure Speech, for example Sweden Central or West Europe.
2. In the Foundry portal, deploy a chat model (`gpt-6-luna`) as **Global Standard** or **Data Zone Standard**. The deployment name goes to `Correction.Deployment` if it is not `gpt-6-luna`.
3. On the resource, under **Keys and Endpoint**, copy key 1 and the region. The endpoint is `https://<resource name>.openai.azure.com`.
4. Enter the endpoint, key and region in Tala's Settings and press **Save**.

## Data and costs

- Azure Speech processes the audio in the resource's region. With `GlobalStandard`, the correction may run in any Azure region; `DataZoneStandard` keeps it in the data zone.
- The resource costs nothing by itself. Speech is billed per audio hour, the model per token; Tala's Overview estimates both from the `Pricing` list in `settings.json`.
- After rotating keys in Azure, enter the new key in Tala's Settings. Rerunning the script prints the current key.
