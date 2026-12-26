# job-platform-app-svc

Application service for the Vietnam Job Platform: job applications, CV storage and scoring, interviews and candidate email. .NET 10, port 5004.

## Run

Prerequisites: `mise`, PostgreSQL (from the infra stack), and `GITHUB_TOKEN` with `read:packages` for NuGet restore.

```bash
mise trust && mise install
# export the variables below, then:
dotnet run --project src/App.Api -- migrate
mise run run          # http://localhost:5004/health
```

## Test

```bash
mise run build && mise run test && mise run format
mise run ef-check
```

Tests need PostgreSQL on `localhost:5432` (`postgres`/`postgres`), or set `TEST_POSTGRES`.

## Configuration

The service reads environment variables only; it does not load `.env`. `mise run sync-env` (bash, with the infra repo cloned next to this one) writes `.env` with the dev values.

| Variable | Notes |
|---|---|
| `DATABASE_URL_APP` | Required outside Development |
| `Jwt__MetadataAddress` | Required outside Development. auth-svc discovery URL |

Other settings (internal tokens, CV path, scoring, email): see [AGENTS.md](AGENTS.md).

## More

- Full stack: [job-platform-infra](https://github.com/dut-pbl6-2026/job-platform-infra#readme)
- Specification: [job-platform-docs](https://github.com/dut-pbl6-2026/job-platform-docs)
