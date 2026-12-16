# Banking U2 - Token-based authentication

.NET 10 / ASP.NET Core web application with PostgreSQL 18, a simulated external provider and Docker Compose.
Student: Rommel Sahid Bosquez Felix. Assigned domain: Banking System.

The banking application of the previous activity (customers, accounts, ACID transfers, Circuit Breaker)
now requires authentication through Google, GitHub or Auth0, and its API accepts signed JWTs.

## Architecture

```text
Browser (wwwroot/app.js, auth.js)
   |  HttpOnly session cookie, or  Authorization: Bearer <JWT>
   v
ASP.NET Core  ->  Smart scheme: no Bearer         -> Session   (cookie + server-side session)
                                Bearer, iss=local -> LocalJwt  (HS256, JWT_SIGNING_KEY)
                                Bearer, iss=Auth0 -> Auth0Jwt  (RS256, JWKS public keys)
              ->  Authorization policy: bank:read or bank:write  (401 / 403)
              ->  Banking endpoints -> services -> PostgreSQL / external provider
```

| File | Responsibility |
|---|---|
| `src/BankingApp/Auth/AuthOptions.cs` | Reads the environment variables; scheme and permission names |
| `src/BankingApp/Auth/AuthenticationSetup.cs` | Google, GitHub, Auth0, cookie and JWT validation schemes; policies |
| `src/BankingApp/Auth/IdentityMapper.cs` | Common profile for the three providers; assigns permissions |
| `src/BankingApp/Auth/SessionStore.cs` | Server-side sessions; enables real logout |
| `src/BankingApp/Auth/LocalJwtService.cs` | Issues local JWTs and defines their validation rules |
| `src/BankingApp/Auth/AuthResponses.cs` | JSON responses for 401 and 403 |
| `src/BankingApp/Auth/AuthEndpoints.cs` | Login, logout, token and protected demonstration routes |
| `src/BankingApp/Program.cs` | Middleware order and protection of every banking endpoint |
| `src/BankingApp/wwwroot/auth.js` | Login screen, decoded JWT and access-control tests |

## Configuration

All settings are environment variables. `.env.example` documents each one; `.env` holds the real
values and is excluded from Git and from the Docker image.

1. Run `powershell -ExecutionPolicy Bypass -File .\scripts\Preparar.ps1`.
   It creates `.env` and generates `POSTGRES_PASSWORD` and `JWT_SIGNING_KEY` randomly.
2. Complete `.env` with the credentials of each provider:

| Provider | Where | Address to register |
|---|---|---|
| Google | Google Cloud Console > Credentials > OAuth client (Web application) | `http://localhost:5080/signin-google` |
| GitHub | Settings > Developer settings > OAuth Apps | `http://localhost:5080/signin-github` |
| Auth0 | Applications > Regular Web Application | `http://localhost:5080/signin-auth0` (callback), `http://localhost:5080/` (logout) |

3. In Auth0 also create an API: its Identifier is `AUTH0_AUDIENCE`, with RS256, **Enable RBAC** and
   **Add Permissions in the Access Token**. Create `bank:read` and `bank:write` and assign them to your user.
   The web application must be authorized to access that API.
4. Set `BANK_OPERATORS` with the verified emails or `github:<login>` that may modify data.

A provider without credentials appears as "Not configured"; the others keep working.

## Run

Open Docker Desktop, wait for the engine, and run:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\Iniciar.ps1
docker compose logs -f app
```

If the computer does not allow PowerShell scripts, copy `.env.example` to `.env`, write two random values of at least
32 characters in `POSTGRES_PASSWORD` and `JWT_SIGNING_KEY`, and run `docker compose up --build -d` in this folder.

Open **http://localhost:5080**
(use `localhost`, not `127.0.0.1`, because the registered callbacks use that name).
Run the script again after changing the code or `.env`.

## Endpoints

| Route | Access |
|---|---|
| `GET /health`, `GET /api/auth/providers` | Public |
| `GET /auth/login/{google,github,auth0}` | Public: starts the login |
| `GET /signin-google`, `/signin-github`, `/signin-auth0` | Provider callbacks |
| `POST /auth/logout`, `GET /api/auth/session`, `POST /api/auth/token` | Browser session |
| `GET /api/auth/auth0-token`, `GET /api/auth/github-profile` | Browser session of that provider |
| `GET /api/secure/identity`, `/api/accounts`, `/api/customers`, `/api/transactions`, `/api/loans`, `/api/dashboard`, `/api/circuit`, `/api/provider` | `bank:read` |
| `GET /api/secure/operator`, `POST /api/transfers`, `POST/PUT/DELETE /api/customers`, `POST /api/provider/{mode}`, `POST /api/demo/concurrency` | `bank:write` |

## Tests

From the web page: sign in, open **Security** and press **Run all tests**. Log out to see the rejected
requests made with the closed session and the old JWT.

From PowerShell (press **Copy token** in the Security page and paste it when asked):

```powershell
powershell -ExecutionPolicy Bypass -File .\tests\AuthTests.ps1   # 200, 401 and 403
powershell -ExecutionPolicy Bypass -File .\tests\Probar.ps1      # original functionality, operator token
```

| Situation | Status | Code |
|---|---|---|
| No cookie and no token | 401 | `missing_credentials` |
| Modified token | 401 | `invalid_signature` |
| Expired token | 401 | `token_expired` |
| Wrong issuer or audience | 401 | `invalid_issuer`, `invalid_audience` |
| Local token used after logout | 401 | `session_ended` |
| Valid token without the permission | 403 | `insufficient_permissions` |
| Valid token with the permission | 200 | - |

## Known limits

- Any account that can sign in receives `bank:read`, because the data is sample data.
- Sessions are stored in memory: restarting the container closes them. Several replicas would need Redis.
- An Auth0 access token stays valid until `exp` even after logout; local JWTs are revoked at once.
- The local environment uses HTTP on `localhost`. A real deployment must use HTTPS.

## Original functionality

Customers (CRUD with logical deletion), accounts, transfers with COMMIT/ROLLBACK, loans, and a laboratory for
concurrency and Circuit Breaker. The operator of a transfer is now the authenticated user.

| Concept | Location |
|---|---|
| SOLID, Proxy, Observer | `Services/Transfers.cs`, `Domain/Contracts.cs` |
| Adapter, Circuit Breaker | `Services/ExternalIntegration.cs` |
| Atomicity, isolation, durability | `Data/BankRepository.cs` and the `banking_data` volume |
| Consistency | `db/01_banking.sql` constraints |

Database console: `docker compose exec postgres psql -U banking -d banking_system`.
Backup and restore: `scripts/Respaldar.ps1` and `scripts/Restaurar.ps1`.
Stop and keep the data: `docker compose down`. **Do not use `down -v`: it deletes the data volume.**

The database is adapted from https://github.com/nishanaryal/banking-db-practice (original copy in `original/`).
