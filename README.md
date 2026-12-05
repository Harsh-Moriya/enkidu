# Enkidu

A personal agent you run yourself, with a small core and behavior defined in files you can read and edit.

Enkidu is in early development. You can chat with it in a terminal, but no language model is connected yet: a built-in fake model answers every message with the same text.

## Requirements

- Windows or Linux
- [.NET SDK 10.0.300](https://dotnet.microsoft.com/download/dotnet/10.0) or a later feature band of .NET 10

## Build and test

```
dotnet build
dotnet test
```

## Chat

```
dotnet run --project src/Enkidu
```

```
Starting the enkidu service...
Type a message. /exit leaves, and the service keeps running.
> Hello, Enkidu
This is a canned reply from Enkidu's built-in fake model. No language model is connected.
>
```

Each run starts a new conversation. Leave with `/exit`, or end the input with Ctrl+D (Linux) or Ctrl+Z then Enter (Windows).

The chat talks to a service on your machine, and starts one in the background if none is running. The service outlives the chat: neither leaving nor pressing Ctrl+C ends it, and a reply in progress is finished and stored. If the connection drops during a reply, the chat reconnects and carries on where it was. Input and output through pipes and files are read and written as UTF-8.

To stop the service:

```
dotnet run --no-build --project src/Enkidu -- stop
```

On Windows a running service keeps its program files in use, so a build after a code change fails until you stop it. `--no-build` runs what is already built.

The chat says so when the running service was built from different code than the chat itself, and refuses a service that speaks another version of the API. Stopping the service and chatting again switches to the new one.

## Run the service in the foreground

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
| `~/.enkidu/state/` | Database, lock file, the running service's address and process id, and logs (JSON lines, one file per day, the latest 14 kept) |
| `%APPDATA%\enkidu\secrets.env` (Windows) or `~/.config/enkidu/secrets.env` (Linux) | Secrets, including the generated API token |

The environment variables `ENKIDU_HOME` and `ENKIDU_CONFIG_DIR` move the two folders, and `ENKIDU_API_TOKEN` takes the place of the token in the file.

To use another port, set it in `config.yaml`:

```yaml
service:
  port: 47318
```

A running service keeps its port until you stop it. Until then the chat and `stop` still reach it, and the chat says which port it is on.

A running service picks up a token changed in `secrets.env` at once. A token in `ENKIDU_API_TOKEN` is read when the service starts, so stop the service before changing it.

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
| `POST /v1/conversations` | `201` with a new conversation. The body is optional: `{"spaceId": "<uuid>"}` |
| `POST /v1/conversations/{id}/messages` | `202` with the message and turn ids. The body is `{"content": "..."}` |
| `GET /v1/conversations/{id}/events` | The conversation as a stream of server-sent events |

### Conversations

Each message you send starts a turn, in which the model replies. A message sent while a reply is running is accepted and answered afterwards, in the order sent. Replies carry on whether or not any client is connected. A turn that cannot be started ends as `failed` without a `turn.started`, and while the service cannot store how a turn ended, it keeps trying.

PowerShell, with `$token` set as above:

```powershell
$headers = @{ Authorization = "Bearer $token" }
$url = "http://127.0.0.1:47318/v1/conversations"
$id = (Invoke-RestMethod -Method Post -Uri $url -Headers $headers -ContentType application/json -Body '{}').id
Invoke-RestMethod -Method Post -Uri "$url/$id/messages" -Headers $headers -ContentType application/json -Body '{"content":"Hello, Enkidu"}'
curl.exe -N -H "Authorization: Bearer $token" "$url/$id/events"
```

Linux shell, with `token` set as above:

```bash
url=http://127.0.0.1:47318/v1/conversations
id=$(curl -s -X POST -H "Authorization: Bearer $token" $url | grep -o '"id":"[^"]*"' | cut -d'"' -f4)
curl -H "Authorization: Bearer $token" -H 'Content-Type: application/json' -d '{"content":"Hello, Enkidu"}' $url/$id/messages
curl -N -H "Authorization: Bearer $token" $url/$id/events
```

Creating a conversation returns:

```json
{"id":"01a245c2-bc93-75aa-a151-9e2c61e535c7","spaceId":null,"createdAt":"2026-12-05T10:31:59.8914774+00:00"}
```

Sending a message returns:

```json
{"messageId":"01a245c2-bed7-7021-8236-f375c1fed709","turnId":"01a245c2-bed7-77f8-bc27-541c49217400"}
```

### Event stream

The stream first replays what is stored and then follows the conversation live, until you disconnect or the service stops. This is the start of a stream, as it arrives while the reply is being written:

```
event: message.created
data: {"seq":1,"type":"message.created","conversationId":"01a245c2-bc93-75aa-a151-9e2c61e535c7","createdAt":"2026-12-05T10:32:00.470253+00:00","data":{"messageId":"01a245c2-bed7-7021-8236-f375c1fed709","turnId":"01a245c2-bed7-77f8-bc27-541c49217400","role":"user","content":"Hello, Enkidu"}}
id: 1

event: turn.queued
data: {"seq":2,"type":"turn.queued","conversationId":"01a245c2-bc93-75aa-a151-9e2c61e535c7","createdAt":"2026-12-05T10:32:00.470253+00:00","data":{"turnId":"01a245c2-bed7-77f8-bc27-541c49217400"}}
id: 2

event: turn.started
data: {"seq":3,"type":"turn.started","conversationId":"01a245c2-bc93-75aa-a151-9e2c61e535c7","createdAt":"2026-12-05T10:32:00.5069404+00:00","data":{"turnId":"01a245c2-bed7-77f8-bc27-541c49217400"}}
id: 3

event: message.delta
data: {"seq":4,"type":"message.delta","conversationId":"01a245c2-bc93-75aa-a151-9e2c61e535c7","createdAt":"2026-12-05T10:32:00.5642007+00:00","data":{"messageId":"01a245c2-befc-7d53-8b06-879bc9240771","turnId":"01a245c2-bed7-77f8-bc27-541c49217400","text":"This"}}
id: 4
```

| Event | Meaning | `data` |
|---|---|---|
| `message.created` | You sent a message | `messageId`, `turnId`, `role`, `content` |
| `turn.queued` | A reply is waiting to run | `turnId` |
| `turn.started` | The reply is being written | `turnId` |
| `message.delta` | The next piece of the reply | `messageId`, `turnId`, `text` |
| `message.completed` | The finished reply, in full | `messageId`, `turnId`, `role`, `content` |
| `turn.completed` | The turn is over | `turnId`, `status`: `completed`, `failed` or `interrupted` |

An event's `id` is its number within the conversation. To resume after a disconnect, send the last one you saw in the `Last-Event-ID` header, or as `?after=<number>`. The header wins when both are present.

Numbers always increase but can skip: once a reply is complete, its `message.delta` events are removed and `message.completed` stands for them. Treat its `content` as the reply, replacing whatever you assembled from the pieces. The pieces of a failed or interrupted reply are kept.

Stopping the service ends the running reply as `interrupted` and closes open streams. Messages still waiting are answered when the service next starts.

### Errors

Errors are [problem details](https://www.rfc-editor.org/rfc/rfc9457) with a `code` field:

| Status | `code` | Cause |
|---|---|---|
| `400` | `invalid_request` | A missing or empty `content`, a body that is not JSON, or a stream position that is not a number of 0 or higher |
| `401` | `unauthorized` | A missing or wrong token |
| `404` | `not_found` | No such address |
| `404` | `conversation_not_found` | No such conversation |
| `415` | `invalid_request` | A body not sent as `application/json` |
| `500` | `internal_error` | The service failed; the log has the details |

This is the response to a request without a valid token:

```json
{"type":"https://tools.ietf.org/html/rfc9110#section-15.5.2","title":"Unauthorized","status":401,"traceId":"00-44e0d44dab53f3fb1111fac9e85f88b3-5ee9926b3c4bded5-00","code":"unauthorized"}
```
