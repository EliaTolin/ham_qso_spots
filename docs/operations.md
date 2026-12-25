# Operations

## Where it runs

| | |
|---|---|
| Coolify | `https://coolify.auroradigital.it`, project **HamQSO**, environment `production`, application **HamQSO_Spots** (uuid `7o5wrv0wfsljg0sj7bxykspy`), server `localhost` (Oracle VPS `130.61.220.143`) |
| Build | Docker Compose from `compose.yaml` of this repo, via the GitHub App `elia_tolin_github` |
| Deploy | **automatic at every push to `main`** (server and Mosquitto images rebuilt, containers restarted) |
| Domain | `spot.hamqso.app` (TLS by Coolify/Traefik) |

Routing set in Coolify (Domains of the compose services):

| URL | Goes to |
|---|---|
| `https://spot.hamqso.app` | `server:8080` (`/health`, `/v1/spots`, `/v1/dx/spots`, `/v1/proxy/*`, `/v1/rbn/*`: a long-lived SSE response, up to 15 min) |
| `https://spot.hamqso.app/mqtt` (WebSocket) | `mosquitto:9001` (prefix stripped) |

Port `8081` of the server (`/mqtt/*`, broker auth) and `1883` of Mosquitto (the server publishing) are not exposed.

## Configuration

`src/HamQso.Spots.Host/appsettings.json` holds the defaults; environment variables override any key (`Section__Key`, `Telnet__Nodes__0__Enabled=false`).

| Section | Keys |
|---|---|
| `Server` | `PublicPort` (8080), `InternalPort` (8081) |
| `ConnectionStrings:Spots` | Postgres connection |
| `Telnet` | `Callsign` (`N0CALL-87`; never a callsign of ours, B361: if nodes refuse it, another generic login), `Backlog` (50), `IdleTimeout` (5 min), `ConnectTimeout` (10 s), `LoginFallback` (4 s), `BacklogDelay` (2 s), `MaxBackoff` (2 min), `Nodes[]` (`Name`, `Host`, `Port`, `Enabled`) |
| `Feeds:<name>` | `HamQTH`, `DXSummit`, `POTA`, `SOTA`, `WWFF`: `Enabled` (true), `Interval` (SOTA at least `00:01:00`: a shorter one stops the server at start) |
| `Mqtt` | `Host`, `Port` (1883), `ClientId`, `Username` (`ingestor`), `Password` |
| `Supabase` | `Url`, `SecretKey` (alerts, and reading the callsign of a profile for `/v1/dx/spots`; when missing the server still starts, with both off and a warning at start: `Alerts OFF`, `Spot sending OFF`), `AlertsFunction` (`alert_spots`), `ReaderUrls` (projects whose users may only read: HamQRG) |
| `Cors` | `Origins`: the web app origins allowed to call the API (exact, or `scheme://host:*` for any port). Production: `https://app.hamqso.app` and `https://assistenza.hamqso.app` (F365, the same app opened from the backoffice; in `appsettings.json`; another address: change it there, or a Coolify variable `Cors__Origins__0`). Development: `http://localhost:*`, `http://127.0.0.1:*` |
| `Proxy` | `Timeout` (30 s), `MaxBodyBytes` (10 MB). The services are a fixed list in code (`ProxyAllowlist`), not configuration. Limits in code: 120 calls a minute per user, 300 per client address (IPv6 by /64), 2000 for all accounts and 1000 for all anonymous users |
| `Rbn` | The RBN feed of the coverage test: `Host` (`telnet.reversebeacon.net`), `Port` (7000), `Callsign` (`N0CALL-87`, the server's login), `ConnectTimeout` (10 s), `LoginFallback` (4 s), `IdleTimeout` (2 min without data: reconnect), `Linger` (1 min after the last listener, only without `AlwaysOn`), `MaxBackoff` (2 min), `MaxStreamDuration` (15 min), `Heartbeat` (15 s). F71: `AlwaysOn` (true; false in Development: the connection stays open for good, the skimmer activity is counted and the node list read), `NodesUrl` (`https://www.reversebeacon.net/cont_includes/status.php?t=skt`), `NodesInterval` (30 min), `ActivityFlush` (30 s) |
| `PskReporter` | Who hears me now, `GET /v1/psk` (F346): `Enabled` (true; false in Development; needs no secret; off = the stream answers with an empty snapshot and `down`), `Heartbeat` (15 s), `MaxStreamDuration` (15 min). The connection is the one of the callsign protection and keeps its settings: `Protection:PskReporterHost`, `PskReporterPort`, `PskReporterTls`, `PskReporterMaxCallsigns` (5000 for both, the protected first). In Development port 1883 without TLS: .NET on macOS cannot check the revocation of the feed's certificate and refuses it; on Linux (production) TLS works (checked 23/12/2026) |
| `ForwardedHeaders` | `TrustedNetworks`: the networks whose `X-Forwarded-For` gives the client address (the last entry only). Default `10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16`: Traefik in the Docker network. If the server's ports are ever published outside the Docker network, or another proxy (a CDN) is put in front, set this to the exact proxy addresses, or every client would share the proxy's address limit, or could claim any address |
| `DxSend` | `Enabled` (true; false in Development, and in Development only a node on this machine is allowed). The node users spot on through the server: `Host` (`dxfun.com`), `Port` (8000), `LoginTimeout` (15 s), `LoginFallback` (4 s), `WelcomeSilence` (2 s), `ReplyWindow` (2 s), `MaxSessions` (50, one per user; beyond it the least recently used idle session is closed, 503 `busy` only when all are sending), `IdleTimeout` (3 min) |
| `CallsignDirectory` | `Enabled` (true; false in Development): the weekly import of the national licence registers (F154). State per register in the table `callsign_registry_runs` (`last_success_at`, `callsigns`, `last_error`) |
| `Stations` | `Enabled` (true; false in Development): the downloads of the open station data (F257). State per source in `station_source_runs` |

Options are validated at startup: a missing required value stops the server with a clear error.

The VOACAP service of the coverage test (F71) is a separate Coolify application from this repo (`voacap/Dockerfile`, `https://voacap.hamqso.app`): see [voacap/README.md](../voacap/README.md#deploy-coolify).

The UDP ingest service (F261, `udp.hamqso.app`, UDP 20000–29999) is another separate Coolify application, **HamQSO_UDPIngest** (`deploy/udpingest/compose.yaml`): see [udp-ingest.md](udp-ingest.md#deploy). Its only public HTTP is `https://udp.hamqso.app/health` (Coolify domain `https://udp.hamqso.app:18261` on the service `udpingest`).

### Host firewall (UDP ingest)

The UDP ingest is on the host network, with `/health` on `10.0.1.1:18261` for Traefik. The host drops TCP 18261 from the internet, next to the rules for port 111 in `/etc/iptables/rules.v4` (loaded at boot by `netfilter-persistent`; never save the Docker chains there):

```
-A INPUT -i enp0s6 -p tcp -m tcp --dport 18261 -j DROP
```

Check from outside: `nc -z -w5 <VPS address> 18261` must fail, `curl https://udp.hamqso.app/health` must answer.

## Secrets

| Secret | Production | Local development |
|---|---|---|
| Supabase secret key (`sb_secret_…`, the project's `default` key; alerts and profile reads) | Coolify variable `SUPABASE_SECRET_KEY` | `dotnet user-secrets set "Supabase:SecretKey" … --project src/HamQso.Spots.Host` |
| Broker password of `ingestor` | Coolify variable `MQTT_INGESTOR_PASSWORD` (random) | `Mqtt:Password` in user secrets |
| Postgres password | Coolify variable `POSTGRES_PASSWORD` (random) | compose env file |
| Coolify API token (for scripted changes) | — | `~/.config/hamqso/coolify.env` (mode 600), never in a repo |

Nothing secret is in the repo; `.env` is git-ignored.

### Changing a secret

- **Supabase key** (for example after a rotation in the Supabase dashboard): set the new value in Coolify `SUPABASE_SECRET_KEY`, redeploy. Until then `/health` shows `alerts: failing` and `POST /v1/dx/spots` answers 500 (the profile cannot be read).
- **Broker password**: set `MQTT_INGESTOR_PASSWORD` in Coolify, redeploy. It is the only place: Mosquitto asks the server, which compares it.
- **Postgres password**: changing `POSTGRES_PASSWORD` does **not** change the password of a database already created in the volume. Change it inside Postgres first (`alter user spots password '…'` from the Coolify terminal of the `postgres` container), then the variable, then redeploy.

## Monitoring

Uptime Kuma (Aurora), monitors of type **HTTP(s) - Keyword** on `https://spot.hamqso.app/health`, 60 s, 2 retries, notification AuroraStatus, certificate expiry on (the second and third names are the ones suggested when they were set up; check them in Uptime Kuma):

| Monitor | Keyword | Down means |
|---|---|---|
| HamQSO_Cluster | `"broker":"ok"` | server down, or the apps get no news |
| HamQSO_Avvisi | `"alerts":"ok"` | alerts do not reach Supabase |
| HamQSO_Archivio | `"archive":"ok"` | Postgres down: no news (no seq) and no lists |
| HamQSO_RBN (to add, F71) | `"rbn":"ok"` | the RBN connection is down: no coverage test spots, no "listening" skimmers (the forecast falls back to the country, the test still runs) |
| HamQSO_Stazioni (to add, F257) | `"stations":"ok"` | LoTW, eQSL AG or PSKReporter not downloaded for too long: the app shows older data, nothing urgent |

The UDP ingest has its own monitor, **HamQSO_UDPIngest**, on `https://udp.hamqso.app/health` with keyword `"backend":"ok"`: see [udp-ingest.md](udp-ingest.md#monitoring).

`/health` answers 200 also when Degraded, so a plain HTTP monitor would not see these. A monitor on `"status":"Healthy"` is not used: one telnet node reconnecting for a few minutes is normal and would page.

Logs: Coolify → HamQSO_Spots → Logs (per container). Source failures are logged as warnings `Source <name> failing: <reason>`, failed steps as errors `Ingestion step <step> failed`. A group of alerts that failed is the warning `Alerts: a group of <n> spots failed at attempt <n>` (it is tried again by itself), alerts lost for good the error `Alerts: <n> spots given up: <reason>`; spots the archive never took the error `Archive: <n> spots never saved: <reason>` (B533). A call that Supabase did not answer in time is the warning `Supabase <alerts|keys>: no answer in <10|5> s (timeout number <n> since the start)` (B532): alerts are tried again by themselves, for the keys the old ones stay in use. RBN streams are logged when they end as `RBN stream of user <id> for <callsign>: <n> lines, <closed|time_limit>`; a dropped RBN connection as the warning `RBN <host> connection dropped: <reason>` (it reconnects by itself) and `rbn: failing` in `/health` until the next spot; a node list that cannot be read as `Source rbn_nodes failing: <reason>` (`format changed`: the page of reversebeacon.net changed, see below); PSK Reporter streams as `PSK Reporter stream of user <id> for <callsign>: <n> stations, <n> hearings, <closed|time_limit>`, its lost connection as the warning `PSKReporter feed <host> not available, retrying: <reason>`; activity not saved as `RBN activity: <n> rows not saved, kept for the next try`. Proxy calls are logged as `Proxy <user> <service> <method> -> <status> in <ms> ms, <up> B up, <down> B down` and nothing else: **never raise `Microsoft.AspNetCore` above `Warning`** (`Information` logs request lines with their query, which carry QRZ and eQSL credentials of the users). Every spot sent for a user is logged as `DX spot by user <id> as <login>: <line> -> <outcome>` (an invalid line is written as `<invalid, N chars>`); a node that cannot be reached also as a warning `DX node <host> unavailable for <login>`, a session closed to make room as `DX sending full: session of <login> closed for a new one`, a refused one as the warning `DX sending busy: <max> sessions open and all sending, <login> refused` (if these show often, raise `DxSend__MaxSessions`). The whole server sends at most 60 spots a minute (503 `busy` beyond). Two users on the same login: the second is refused (the client sees only 503 `busy`) and logged as the warning `DX login <login> in use by another user, refused for user <id>`; repeated, it can mean someone is using another station's callsign (see the trade-off in [architecture.md](architecture.md)).

## When an alarm fires

**First, keep the alerts working** if the server cannot be fixed in minutes: turn the old cron back on (it fetches the sources itself, every minute).

```
supabase db query --linked "select cron.alter_job(1, active := true)"    # from ham_qso_supabase
```

Turn it off again when the server is back, or DX alerts arrive twice (the two use different DX keys):

```
supabase db query --linked "select cron.alter_job(1, active := false)"
```

Then, by alarm:

| Alarm | Look at | Usual causes |
|---|---|---|
| HamQSO_Cluster, `/health` unreachable | Coolify: are the containers running? Logs of `server` | Deploy in progress (a minute), build failed (Deployments tab), VPS down |
| HamQSO_Cluster, `broker: failing` | Logs of `mosquitto` | Mosquitto restarting (configuration), wrong `MQTT_INGESTOR_PASSWORD` |
| HamQSO_Avvisi, `alerts: failing` | Supabase dashboard → Edge Functions → `alert_spots` logs | Secret key rotated or wrong, function not deployed, Supabase incident |
| HamQSO_Archivio, `archive: failing` | Logs of `postgres` and `server` | Postgres down, disk full, password changed only in Coolify |
| A source failing for long (`/health` Degraded) | Logs: `Source <name> failing` | Node down or refusing `N0CALL-87`, API changed, or (since B361) the service refusing requests without a User-Agent: check with `curl -H 'User-Agent:' <url>`; if so, give that client `OutboundHttp.GenericUserAgent` (as the MIC register of Japan), never a User-Agent of ours. The others go on, nothing urgent |
| Web users report "node unavailable" (502) when spotting | Logs: `DX node … unavailable` | DXFun down or slow: point `DxSend__Host`/`DxSend__Port` to another node that accepts user logins, redeploy |
| `rbn: failing` for long | Logs: `RBN … connection dropped` | RBN down, or refusing `N0CALL-87` (DXLab wrote in 2025 that direct telnet logins were being closed): try from the server `telnet telnet.reversebeacon.net 7000`; if the login is refused, ask RBN (Elia) |
| `rbn_nodes: failing` with `format changed` | `curl -H 'User-Agent:' 'https://www.reversebeacon.net/cont_includes/status.php?t=skt' \| head` (no User-Agent, as the server asks) | The site changed the page: fix `RbnNodeListParser` (and its fixture). Until then the last good list is used and the clients see `nodes.stale: true`; skimmers not in it are at the centre of their country |
| HamQSO_Stazioni, `stations: failing` | `select * from station_source_runs` (last_error); logs `Stations: <source> Failed (or TooFew), previous import kept` | A source down or its format changed (fix its parser and fixture); a list shorter than its minimum; PSKReporter refusing the polls |

After any fix: redeploy if needed, check `/health`, run the end-to-end tests ([development.md](development.md)).

## Routine

- **Deploy**: merge to `main` and push; Coolify builds and restarts. Clients are disconnected for a few seconds and reconnect.
- **Outside services see nothing of HamQSO** (B361, rule of Elia): no User-Agent of ours, no `appcontact`, no callsign of ours, no hamqso.app; only SOTA gets `HamQSO/1.0 (IU4VRB; +https://hamqso.app)`, as it asked. Never set `Telnet__Callsign` or `Rbn__Callsign` to a callsign of ours. Details in [architecture.md](architecture.md#outside-services-nothing-that-says-hamqso-b361).
- **Disable a telnet node**: set `Enabled: false` in `appsettings.json` (commit) or a Coolify variable `Telnet__Nodes__<index>__Enabled=false`.
- **Callsign directory** (F154): ~1.2 million rows, about 150-200 MB with indexes; the registers are read once a week (FCC ~200 MB download, Japan 32 requests). A register that keeps failing shows in `callsign_registry_runs.last_error` and in the log (`Callsign directory: <id> failed`); its rows stay as last imported. A changed format usually means fixing that provider and its fixture.
- **Open station data** (F257): the LoTW and eQSL AG lists whole (hundreds of thousands of rows each), PSKReporter and POTA rows kept 90 days. Watch the table sizes the first week.
- **Archive size**: about 11,000 spots a day, 7 days ≈ 80,000 rows ≈ 20 MB; cleaned every hour. RBN activity (F71): about 300 skimmers × a few bands × 1440 minutes ≈ 1 million rows a day at most, 48 hours kept (a few hundred MB at worst; watch the disk the first week).
- **Capacity** (load test 27/10/2026): 500 clients at once with news within 0.9 s (95th percentile); about 900 is the limit. Watch CPU and memory in Coolify before the user count gets close.
- **.NET**: 11.0 RC in production; move to the final 11.0 when it ships (November 2026): `global.json`, `Dockerfile` images, package versions.

## Known gaps

- No rate limit on `/v1/spots` (sending spots has one: 3 a minute and 20 an hour per user, 60 a minute for the whole server, kept in memory, so a restart resets it).
- `/v1/dx/spots` is not in `/health`: the sending sessions open only when a user spots.
- RBN limits (security review F71; in code, like the proxy's): stream `GET /v1/rbn/{call}`: 2 at once per user; anonymous users also 4 at once per client address (`AddressKey`, IPv6 by /64) and 300 at once on the whole server (`WatchRbn`), refused with `429` and `Retry-After: 30`. `GET /v1/rbn/skimmers` (`RbnSkimmersLimiter`): the proxy's `UserLimits` (120 a minute per user, 429) and `AnonymousServerLimits` (1000 a minute for all anonymous users, 503 `busy`); no limit per address, because `coverage_forecast` calls from Supabase's addresses with the user's token. Its answer is cached per band and minutes of the window for 1 minute (`GetListeningSkimmers.CacheFor`). All in memory: a restart resets the counts. If real users are refused often, raise them in code.
- PSK Reporter streams (F346): the same limits as the RBN stream, counted apart (`WatchPsk`). The hearings are in memory only: a deploy empties the last hour of every callsign, and it fills again while people listen. The feed is not in `/health`.
- Container logs are only in the Coolify UI (not reachable by the Coolify API for compose applications).
- Permissions still to ask: DX Summit (no published terms), SOTA commercial licence (`marketing/outreach/04-sota-mt.md`), Reverse Beacon Network (no written terms; Elia writes to them, F71).
