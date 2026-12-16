# GhostfolioSidekick

[![Build & deploy application](https://github.com/VibeNL/GhostfolioSidekick/actions/workflows/docker-publish.yml/badge.svg)](https://github.com/VibeNL/GhostfolioSidekick/actions/workflows/docker-publish.yml)

[![Quality Gate Status](https://sonarcloud.io/api/project_badges/measure?project=VibeNL_GhostfolioSidekick&metric=alert_status)](https://sonarcloud.io/summary/new_code?id=VibeNL_GhostfolioSidekick)

[![Shield: Buy me a coffee](https://img.shields.io/badge/Buy%20me%20a%20coffee-Support-yellow?logo=buymeacoffee)](https://www.buymeacoffee.com/vibenl)

[Deep Wiki](https://deepwiki.com/VibeNL/GhostfolioSidekick)

> **⚠️ Upgrading from an older image version?** The container now runs as non-root (uid `1654`) — read the [release notes](./RELEASE_NOTES.md) before upgrading; old data volumes need a one-time `chown`.

Continuous running Docker container (sidecar) that automatically imports files from brokers & crypto exchanges. 
Program checks every hour for new transactions and inserts them in ghostfolio. 
Can also correct & remove transactions if changed or source file deleted.

Additionally, maintains symbols automatically (self-hosted only):
 - Set trackinsight property of symbols
 - Create manual symbols
 - Delete symbols that are no longer used

For non-self-hosted instances (shared accounts), the sidekick runs in non-admin mode:
 - No admin-only endpoints are called (platforms, symbol profiles, market data)
 - Default targets self-hosted (`ALLOW_ADMIN_CALLS=true`); set `ALLOW_ADMIN_CALLS=false` for shared/non-self-hosted instances
 - Platforms cannot be created automatically; configure them in Ghostfolio first
 - Symbol profile sync is skipped gracefully

### Setting up for Official Ghostfolio (ghostfol.io)

When syncing to the official hosted Ghostfolio instance, you need to configure the sidekick for non-admin mode with appropriate throttling:

```yaml
ghostfoliosidekick:
  image: vibenl/ghostfoliosidekick:latest
  container_name: Ghostfolio-Ghostfoliosidekick
  hostname: ghostfoliosidekick
  security_opt:
    - no-new-privilege:true
  environment:
    - GHOSTFOLIO_URL=https://app.ghostfol.io
    - GHOSTFOLIO_ACCESTOKEN=your-user-token
    - FILEIMPORTER_PATH=/var/lib/data
    - CONFIGURATIONFILE_PATH=/var/lib/data/config.json
    - ALLOW_ADMIN_CALLS=false
    - TROTTLE_WAITINSECONDS=60
  restart: always
  volumes:
    - /volume1/docker/ghostfolio/sidekick:/var/lib/data:r
  depends_on:
    ghostfolio:
      condition: service_started
```

**Required settings for official Ghostfolio:**

| Setting | Value | Reason |
|---------|-------|--------|
| `ALLOW_ADMIN_CALLS=false` | `false` | Official Ghostfolio does not grant admin access; admin endpoints will be rejected |
| `TROTTLE_WAITINSECONDS=60` | `60` | Respects Ghostfolio's rate limits to avoid being blocked |

**Important notes:**

- **Runtime**: With 60s throttle between API calls, each sync run is limited to a maximum of 1 hour. Activities are synced incrementally — partial syncs accumulate over multiple runs until everything is complete.
- **Platform setup**: Platforms cannot be created automatically. Create your platform (e.g., "Ghostfolio.com") in the Ghostfolio UI first, then reference it in your config file.
- **Symbol maintenance**: Symbol profile sync is skipped in non-admin mode. Symbols will be resolved via Ghostfolio's built-in market data.
- **User token**: Use your personal access token from Ghostfolio (Settings → API Access), not an admin key.

( more to come? Help is always welcome! )

## Setup

### Ghostfolio
* Create an account in ghostfolio using anonymous option save your **KEY**.
* Create the relevant accounts in ghostfolio.

### Folder structure

FileImporterPath should point to a folder with the following structure:
 * Account Name
   * File1.csv
 * Account Name 2
   * File2.csv
   * File3.csv

Assuming you configured an account with the name 'Trading 212' and an account with 'De Giro' in ghostfolio, the following structure should be used.
For example:
* Trading 212
  * Export2023.csv
* De Giro
  * Export2022.csv
  * Export2023.csv

### Configuration File
A single json file that contains mapping to convert currencies and symbols to a symbol that can be found via ghostfolio.
Also allows the following symbol settings
  - Setting Trackinsight on symbols
  - Adding / Updating Manual symbols 

```json
{
    "settings" : {
        "performance.primarycurrency": "USD",
        "dataprovider.preference.order": "COINGECKO;YAHOO",
        "delete.unused.symbols": false,
        "parsers.skip.unknown.transaction.types": false
    },
    "platforms":[
        { "name": "De Giro", "url":"https://www.degiro.nl/" }
    ],
    "accounts":[
        { "name": "De Giro", "currency":"EUR", "platform":"De Giro", "sync-activities": true, "sync-balance": false }
    ],
    "mappings":[
        { "type":"currency", "source":"GBX", "target":"GBp"},
        { "type":"symbol", "source":"USDC", "target":"usd-coin"},
        { "type":"symbol", "source":"BTC", "target":"bitcoin"}
    ],
    "symbols":[
        { "symbol": "VDUC.L", "trackinsight": "VUSC" },
        { "symbol": "VFEM.L", "trackinsight": "VDEM" },
        { "symbol": "DE0001102333", "manualSymbolConfiguration": { "currency":"EUR", "isin":"DE0001102333","name":"Bond Germany Feb 2024","assetSubClass":"BOND","assetClass":"EQUITY" } },
        { "symbol": "PhysicalGoldEuroPerKilogram", "manualSymbolConfiguration": { "currency":"EUR", "isin":"PhysicalGoldEuroPerKilogram","name":"Physical Gold EUR/KG","assetSubClass":"PRECIOUS_METAL","assetClass":"COMMODITY" } }
    ],
    "benchmarks":[
        { "symbol": "^AEX" },
        { "symbol": "^SPX" }
    ]
}
```

> **Notes:**
> - `performance.primarycurrency`: default is `"EUR"`
> - `dataprovider.preference.order`: default is `"YAHOO,COINGECKO"`
> - `delete.unused.symbols`: default is `true`. Note generated symbols like INTEREST and FEE are always deleted since they can't be reused.
> - `parsers.skip.unknown.transaction.types`: default is `false`. When `true`, unknown transaction types in CSV exports (e.g. Trade Republic, Trading212, Coinbase, Bitvavo, Nexo, Trine, Centraal Beheer, Generic) are skipped with a warning instead of aborting the import. Skipped rows may include cash movements, so account balances can become inaccurate. 
> - `sync-activities` is `true` by default; `sync-balance` is `true` by default.

#### Settings

##### use.dust.threshold (Experimental)
This settings does control if a workaround is used for dust (very small amount that cannot be sold or due to rounding errors).
The amount is the total value of the assets (thus quantity times unitprice). Unitprice is converted to the currency defined by *use.dust.currency*.

For crypto specifically, another setting will take presidence. See ***use.crypto.workaround.dust.threshold***. This due to the likelyness of higher values for the dust of cryptocurrencies.

##### use.crypto.workaround.dust.threshold (Experimental)
This settings does control if a workaround is used for dust (very small amount that cannot be sold or due to rounding errors).
The amount is the total value of the assets (thus quantity times unitprice). Unitprice is converted to the currency defined by *use.dust.currency*.

##### use.crypto.workaround.stakereward.add.to.last.buy (Experimental)
This settings does control if a workaround is used for staking rewards. 
If set to true, the staking reward is added to the last buy activity.

#### Platform and Account
Creates platforms and accounts if not yet created

Fields are identical to the UI

#### Benchmarks
Add a symbol as a benchmark

#### Mappings
Change an identifier from the imported files to be compatible with Ghostfolio (for example, certain symbols may not be found by Ghostfolio, so we can substitute the identifier with one that is recognized)

| Fieldname | Type | Description |
|--|--|--|
| type | one of: 'currency', 'symbol' | The type of mapping to be applied |
| source | any string | the name of the symbol as it appears in the csv files |
| target | any string | the name of the symbol to use within Ghostfolio |

#### Symbols
Maintaining symbols in ghostfolio

| Fieldname | Type | Description |
|--|--|--|
| symbol | any string | The name of the symbol|
| trackinsight | any string | The trackinsight key to be set |
| manualSymbolConfiguration | ManualSymbolConfiguration | see ManualSymbolConfiguration. Will be created if it does not exists |

##### ManualSymbolConfiguration

| Fieldname | Type | Description |
|--|--|--|
| currency | any string | The currency of the symbol |
| isin | any string | The ISIN to be set |
| name | any string | The name of the symbol |
| assetSubClass | one of: 'CRYPTOCURRENCY', 'ETF', 'STOCK', 'MUTUALFUND', 'BOND', 'COMMODITY', 'PRECIOUS_METAL', 'PRIVATE_EQUITY'| Same list as Ghostfolio |
| assetClass | one of: 'CASH', 'COMMODITY', 'EQUITY', 'FIXED_INCOME', 'REAL_ESTATE' | Same list as Ghostfolio |
| scraperConfiguration| object with url, selector and optional locale | The scraperconfiguration as used in Ghostfolio (NOTE: no support for headers yet)|

### Supported formats
The goal is to support all platforms as best as possible. Due to the continuous growth of Ghostfolio, new features may be added when possible.

| Platform | Source of the files | Documentation |
|--|--|--|
| Bitvavo (Broker) | Export of transaction history | |
| Bunq (Bank) | Export CSV (Semicolon delimited) | |
| Centraal Beheer (Broker) | Export of transaction history (CSV, Semicolon delimited) | |
| Coinbase (Broker) | Export of transaction history | |
| De Giro | Export of account history (Language dependent, NL and PT supported currently) | [Documentation](./Documentation/Parsers/DeGiro.md) |
| Generic importer | See below | |
| Nexo (Broker) | Export of transaction history | |
| NIBC (Bank) | Export CSV (Semicolon delimited) | |
| Scalable Capital (Prime only) | The CSV files export via the transaction view | |
| Trade Republic | CSV transaction export (recommended) | [Documentation](./Documentation/Parsers/TradeRepublic.md) |
| Trading 212 | Export of transaction history | [Documentation](./Documentation/Parsers/Trading212.md) |
| Trine | Export of transaction history (CSV) | |

#### Generic import format
Beside the supported exchanges and brokers there is also a generic format. 
This format is only usefull for stocks at the moment, not for cryptocurrency:

| Field | Value(s) | 
| ----- | ----- |
| ActivityType | BUY ,SELL, DIVIDEND and INTEREST | 
| Symbol | The symbol to search
| Date | The date, yyyy-MM-dd |
| Currency | The currency of the unitprice and fee |
| Quantity | The amount of units |
| UnitPrice | The paid price per unit |
| Fee | The total fee paid for the transaction. Is optional |
| Tax | The total tax on the transaction, is used to adjust the unitprice. Is optional |
| Description | A description, not used in ghostfolio itself. Is optional |
| Id | The transaction id. Is optional |

For stock splits there is a seperate format
| Field | Value(s) | 
| ----- | ----- |
| Symbol | The symbol to search
| Date | The date, yyyy-MM-dd |
| StockSplitFrom | The number of stock in the old situation |
| StockSplitTo | The number of stock in the new situation |

##### Example

File1:
ActivityType,Symbol,Date,Currency,Quantity,UnitPrice,Fee
BUY,US67066G1040,2023-08-07,USD,0.0267001000,453.33,0.02

File2:
Symbol,Date,StockSplitFrom,StockSplitTo
US67066G1040,2023-08-07,1,3

## Run in Docker
The docker image is named: vibenl/ghostfoliosidekick

Example docker-compose.yml:
```
ghostfoliosidekick:
	image: vibenl/ghostfoliosidekick:latest
	container_name: Ghostfolio-Ghostfoliosidekick
	hostname: ghostfoliosidekick
	security_opt:
		- no-new-privileges:true
	environment:
		- GHOSTFOLIO_URL=url
		- GHOSTFOLIO_ACCESTOKEN=abc
		- FILEIMPORTER_PATH=/var/lib/data
		- CONFIGURATIONFILE_PATH=/var/lib/data/config.json
	restart: always
	volumes:
		- /volume1/docker/ghostfolio/sidekick:/var/lib/data:r
	depends_on:
	ghostfolio:
		condition: service_started
```

The container runs as an unprivileged user (`app`, uid `1654`). If your data volume was created by an older image version that ran as root, change its owner once before upgrading:

```
docker run --rm -v /volume1/docker/ghostfolio/sidekick:/data alpine chown 1654:1654 /data
```

### What's new / upgrading?
See [RELEASE_NOTES.md](./RELEASE_NOTES.md) — highlights: PortfolioViewer is now served from this container on ports 80/443, and the image runs as a non-root user (uid `1654`).

### Settings
| Envs |Description  |
|--|--|
|**GHOSTFOLIO_URL**  | The endpoint for your ghostfolio instance.   |
|**GHOSTFOLIO_ACCESTOKEN**  | The token as used to 'login' in the UI |
|**FILEIMPORTER_PATH**  | The path to the files (see [Import Path]) |
|**DATABASE_PATH** | The path to the database file. If it is only a path the file will be named 'ghostfolio.db'. In case this variable is not specified, it will be placed in the **FILEIMPORTER_PATH**. |
|**CONFIGURATIONFILE_PATH**  | (optional) The path to the config file, for example '/files/config/config.json' |
|**TROTTLE_WAITINSECONDS**  | (optional) The time in seconds between calls to Ghostfolio. Defaults to no waittime. |
|**ALLOW_ADMIN_CALLS**  | (optional) Set to `false` to run in non-admin mode (for shared/non-self-hosted Ghostfolio instances). Defaults to `true`. |
|**DATABASE_QUERY_TIMEOUT_SECONDS**  | (optional) Database query timeout in seconds for complex queries. Defaults to `120`. |
|**ENABLE_DATABASE_PERFORMANCE_LOGGING**  | (optional) Enable detailed database performance logging. Defaults to `false`. |
|**BACKUP_FOLDER_NAME**  | (optional) Folder name for database backups. Defaults to `GHOSTFOLIOSIDEKICKBACKUPS`. |
|**MAX_BACKUP_COUNT**  | (optional) Maximum number of compressed backups to keep. Defaults to `5`. |
|**COINGECKO_CACHE_EXPIRY_DAYS**  | (optional) HTTP cache expiry in hours for CoinGecko API calls. Defaults to `24`. |
|**YAHOO_CACHE_EXPIRY_DAYS**  | (optional) HTTP cache expiry in hours for Yahoo Finance API calls. Defaults to `24`. |
|**DIVIDENDMAX_CACHE_EXPIRY_DAYS**  | (optional) HTTP cache expiry in hours for DividendMax API calls. Defaults to `168` (7 days). |
|**GHOSTFOLIO_CACHE_EXPIRY_DAYS**  | (optional) HTTP cache expiry in hours for Ghostfolio API calls. Defaults to `168` (7 days). |

### Server-side AI inference (optional)

The Sidekick Assistant can run its LLM on a server instead of in the browser — useful for clients without WebGPU support (mobile browsers, weaker hardware). Inference is delegated to an external [llama.cpp](https://github.com/ggml-org/llama.cpp) `llama-server` container; this image proxies it under `/v1` behind your access token.

```yaml
# add to your docker-compose.yml:
  llama-server:
    image: ghcr.io/ggml-org/llama.cpp:server
    command: --hf-repo ggml-org/Qwen3-4B-GGUF --hf-file Qwen3-4B-Q4_K_M.gguf --host 0.0.0.0
    ports:
      - "8080:8080"

# and point the sidekick at it (add to ghostfoliosidekick.environment):
  - AiServer__BaseUrl=http://llama-server:8080
```

Without `AiServer__BaseUrl` set, server inference stays disabled and the assistant relies on WebLLM in the browser only. For full compatibility with the assistant's model selector, run one of the catalog models (Qwen3 4B/1.7B/0.6B GGUF); see `PortfolioViewer.ApiService/appsettings.json` for details.

**Status**: server-side inference is new and still in alpha — the Local/Server switch in the assistant UI works, but its design may change. Planned improvements include downloading and managing models directly from the UI (today, models are provisioned via `llama-server` flags) and support for more model families beyond Qwen3.

## Contributing

* Feel free to submit any issue or PR's you think necessary
