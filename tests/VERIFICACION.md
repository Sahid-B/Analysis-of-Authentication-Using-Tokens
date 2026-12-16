# Verification of the previous activity

Recorded with PostgreSQL 18 and both .NET 10 services in Docker, before authentication was added.

- Release build of both images without errors.
- Complete run of Probar.ps1: CRUD, Proxy, two observers, Adapter, COMMIT, ROLLBACK after the debit and concurrency.
- Concurrency: initial balance 100, two attempts of 80, exactly one COMMIT, one rejection, source balance 20.
- Circuit Breaker: three errors -> OPEN; fourth request without an external call;
  HALF-OPEN -> OPEN if it keeps failing; HALF-OPEN -> CLOSED after recovery.
- Durability: real restart of app and postgres; movement 1273 was preserved.
- Backup in Custom format restored in banking_restored: 1273 movements and 103 accounts.

The output of that run is in resultado-docker.txt (original log, in Spanish).
The authentication tests are in AuthTests.ps1.
