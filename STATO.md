# Stato Audit — Finding APERTI

## MUST FIX (critico)

| # | Titolo | Azione |
|---|--------|--------|
| 2 | Escape SQL sequenza pre-escape | VERIFICATO: OracleScriptLiteral fa split su `||` PRIMA di chiamare EscapeSqlString, quindi la logica è già corretta. Nessuna modifica necessaria. |
| 5 | Banner TrustServerCertificate mancante | IMPLEMENTATO: banner UI in Connections tab che mostra quando `DBMIGRATOR_TRUST_SERVER_CERTIFICATE=true`. File modificati: `MainWindow.axaml`, `MainWindow.axaml.cs`, `App.axaml`, `ConnectionsLayoutTests.cs` |

## SHOULD FIX (importante)

| # | Titolo | Azione |
|---|--------|--------|
| 8 | Oracle CHR(13)/CHR(10) testo letterale | Sanitize prima della conversione in `FormatSqlValue` (l.1720) |
| 9 | Log rotation senza retry | VERIFICATO: `LoggerService.RotateIfNeeded` ha già 3 tentativi con delay esponenziale (5s, 10s). Nessuna modifica necessaria. |
| 10 | INSERT batch senza limite lunghezza | Calcolare dimensione stimata stringa SQL per batch |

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
| 9 | Log rotation senza retry | ✅ Verificato | Retry già implementato con 3 tentativi |
