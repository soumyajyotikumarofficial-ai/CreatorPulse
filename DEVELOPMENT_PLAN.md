# Current implementation

The next acceptance step needs authorized provider accounts and a dedicated Gemini key. Verify real consent, scoped permissions, token renewal, independent channel selection, insights, quota handling, provider-side revocation and observed scheduled refresh. Verify Meta app review and production retention requirements before sharing the app. Continue to restrict unsupported metrics. Browser regression checks are available through scripts/test-browser.ps1.

## Historical notes from earlier revisions

# Development Plan

1. Backend and demo API implemented.
2. Angular premium dashboard implemented.
3. Python mock AI service implemented.
4. Docker composition and CI pending validation.
5. Live provider authorization pending credentials and documentation verification.
6. Domain entities, provider interfaces and SQLite persistence foundation implemented.

Acceptance criteria: demo runs locally, account isolation is enforced, all metrics are sourced or explicitly unavailable, AI outputs include evidence and limitations, and tests require no real credentials.
