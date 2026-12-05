# Enkidu

A personal agent you run yourself, with a small core and behavior defined in files you can read and edit.

Enkidu is in early development. Its service starts, checks who is calling, reports its status and stops. There is no chat yet.

## Requirements

- Windows or Linux
- [.NET SDK 10.0.300](https://dotnet.microsoft.com/download/dotnet/10.0) or a later feature band of .NET 10

## Build and test

```
dotnet build
dotnet test
```

## Run the service

```
dotnet run --project src/Enkidu -- serve
```

The service prints where it is listening and runs until you press Ctrl+C or send it a stop request. Only one service can use a home folder at a time.

`dotnet run --project src/Enkidu -- --version` prints the version.

## Files

The first run creates what is missing and never overwrites your edits.

| Location | Contents |
|---|---|
| `~/.enkidu/config.yaml` | Settings, all commented out until you change them |
| `~/.enkidu/USER.md`, `~/.enkidu/ENKIDU.md` | Places for facts about you and for instructions; nothing reads them yet |
| `~/.enkidu/state/` | Database, lock file and logs (JSON lines, one file per day, the latest 14 kept) |
| `%APPDATA%\enkidu\secrets.env` (Windows) or `~/.config/enkidu/secrets.env` (Linux) | Secrets, including the generated API token |

The environment variables `ENKIDU_HOME` and `ENKIDU_CONFIG_DIR` move the two folders, and `ENKIDU_API_TOKEN` takes the place of the token in the file.

To use another port, set it in `config.yaml`:

```yaml
service:
  port: 47318
```

## API

The service listens on `127.0.0.1` only, and every request needs the API token.

PowerShell:

```powershell
$token = (Select-String -Path "$env:APPDATA\enkidu\secrets.env" -Pattern '^ENKIDU_API_TOKEN=(.+)$').Matches[0].Groups[1].Value
curl.exe -H "Authorization: Bearer $token" http://127.0.0.1:47318/v1/status
```

Linux shell:

```bash
token=$(grep '^ENKIDU_API_TOKEN=' ~/.config/enkidu/secrets.env | cut -d= -f2-)
curl -H "Authorization: Bearer $token" http://127.0.0.1:47318/v1/status
```

```json
{"version":"0.1.0+77526f7a0f3d1617c63aa3b950559aaa9acb978c","apiVersion":1,"processId":17784}
```

| Request | Result |
|---|---|
| `GET /v1/status` | `200` with the version, API version and process id |
| `POST /v1/service/stop` | `202`, then the service shuts down |

Errors are [problem details](https://www.rfc-editor.org/rfc/rfc9457) with a `code` field. This is the response to a request without a valid token:

```json
{"type":"https://tools.ietf.org/html/rfc9110#section-15.5.2","title":"Unauthorized","status":401,"traceId":"00-44e0d44dab53f3fb1111fac9e85f88b3-5ee9926b3c4bded5-00","code":"unauthorized"}
```
