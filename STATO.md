# Stato Audit — Finding APERTI

## MUST FIX (critico)

| # | Titolo | Azione |
|---|--------|--------|
| 20 | Release GitHub v1.0.85/v1.0.86 con exe rotto | Le release self-contained dal 18/11/2026 (post-migrazione .NET 11) contengono l'ibrido TFM `net11.0` + pin runtime 10.0.13: crash all'avvio verificato sull'exe v1.0.86 (0xE0434352, `FileNotFoundException: System.Runtime 11.0.0.0`). Ri-pubblicare la release dopo il commit del fix #19. **2026-12-12: exe ri-pubblicato localmente e smoke test OK (release\DatabaseMigrator.exe, runtimeconfig embedded 11.0.0); manca solo il publish della release GitHub (workflow release.yml channel=stable su main)** |
| 2 | Escape SQL sequenza pre-escape | VERIFICATO: OracleScriptLiteral fa split su `||` PRIMA di chiamare EscapeSqlString, quindi la logica è già corretta. Nessuna modifica necessaria. |
| 5 | Banner TrustServerCertificate mancante | IMPLEMENTATO: banner UI in Connections tab che mostra quando `DBMIGRATOR_TRUST_SERVER_CERTIFICATE=true`. File modificati: `MainWindow.axaml`, `MainWindow.axaml.cs`, `App.axaml`, `ConnectionsLayoutTests.cs` |

## SHOULD FIX (importante)

| # | Titolo | Azione |
|---|--------|--------|
| — | nessuno | #10 verificato risolto, vedi Finding CHIUSI |

## NICE TO HAVE (backlog)

| # | Titolo | Azione |
|---|--------|--------|
| 14 | Retry esponenziale senza cap temporale | Budget globale = command timeout - overhead |
| 15 | Test coverage UI limitata | Aggiungere test per SelectAll/DeselectAll con filtri |
| 16 | Owner Oracle hardcoded | Spostare lista in `appsettings.json` / env var |

---

## Finding CHIUSI

| # | Titolo | Stato | Note |
|---|--------|-------|------|
| 1 | Credenziali in output debug | ✅ Commitato | `651e253` — rimossi `Debug.WriteLine` da `ConnectionInfo.cs` e `RuntimeOptions.cs` |
| 2 | Escape SQL sequenza pre-escape | ✅ Fixed (no code) | OracleScriptLiteral gestisce correttamente la sequenza di escape |
| 5 | Banner TrustServerCertificate mancante | ✅ Implementato | Banner UI visibile quando env var è attiva |
| 8 | Oracle CHR(13)/CHR(10) testo letterale | ✅ Fixed | `OracleScriptLiteral` converte TUTTI i control char (ASCII 0-31) in CHR(n); estesa condizione `NeedsOracleScriptLiteral` |
| 9 | Log rotation senza retry | ✅ Verificato | Retry già implementato con 3 tentativi |
| 10 | INSERT batch senza limite lunghezza | ✅ Verificato | `RowsPerInsertStatement` (SQL Server) + `EstimateOracleRowsPerBatch` (cap 32000 byte, Oracle/PG) in `DatabaseService.cs`; test E2E wide-table passati |
| 19 | Runtime .NET bundlato 10.0.13 con CVE note | ✅ Fixed | Il bump 10.0.13→10.0.15 era insufficiente: TFM `net11.0` + pin runtime 10.x = ibrido rotto (exe crasha all'avvio). Fix definitiva: `RuntimeFrameworkVersion` → `11.0.0` (unico runtime .NET 11; copre CVE-2026-111497, CVE-2026-109475, CVE-2026-105544, CVE-2026-114155, CVE-2026-118747; CVE-2026-114148irriguardante, solo tarball Linux). Publish verificata: runtimeconfig embedded `net11.0` + `Microsoft.NETCore.App 11.0.0`, smoke test exe OK. I dismissal Dependabot "not_used" del 2026-11-15 erano errati: il pin includeva davvero il runtime |
| 21 | Log con stack trace grezzi (assessment 2026-12-12, obs. #3) | ✅ Fixed | `LoggerService.ScrubSecrets` maschera i valori `Password=`/`pwd=` (plain o quoted, es. TNS Oracle) e i valori `IDENTIFIED BY ...` prima di scrivere su debug.log/error.log, Debug.WriteLine e messaggio UI. Test: `LoggerScrubTests` (9 casi). SECURITY.md regola #7 ora mitigata a livello di scrub |
