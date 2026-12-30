# Current local build

Native registration and recovery for existing Google-only identities, OAuth channel selection, encrypted credential refresh, bounded content sync, optional insights and comment sampling, account dashboards, public YouTube comparisons and local daily briefs are implemented. The user controls all connections. Nothing is posted automatically.

The API owns authorization and orchestration. The Python service handles local analysis, retrieval and optional Gemini templates. Daily summaries use recent observations and include evidence or an exploratory label. Notes stay account-specific. Configure and verify using [API setup](API_SETUP.md).

Daily report attempts are stored separately from social synchronization. The Windows launcher supports both a development proxy and a precompiled Angular build. The isolated verification harness always uses demo authorization and a separate database. No real account data is needed for the recorded walkthrough.

## Boundaries

- No authorized provider or Gemini request has been verified with personal credentials.
- The default refresh requests up to 150 items. Sync__Pages controls the page budget. The historical standout covers stored measurements only. The newest five items receive optional detailed sampling. No assertion is made about all-time rank, Shorts classification, individual views or platform-wide trends.
- YouTube comparisons show public channel and latest upload fields. Instagram competitor discovery, returning viewers, unsupported demographic breakdowns and restricted metrics remain unavailable.
- The first local installation is intended for a single API instance. Keep it running for scheduled jobs. The API applies missed-window recovery and persists attempts. The channel-selection cache is process-local.
- Use a trusted local machine. SQLite holds local notes and eligible comment samples. Limit database and key-ring access to the local user. Verify provider permissions and data retention before enabling optional collection.
- See [progress](../PROGRESS.md) for the verification record.
