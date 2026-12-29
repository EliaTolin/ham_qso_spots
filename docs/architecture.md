# Architecture

## Why it exists

Before this server every HamQSO phone opened its own telnet connection to a DX cluster node and polled HamQTH, POTA, SOTA and WWFF on its own (every 3 s before B20). SOTA complained about the traffic. Now the server asks every source once for all of HamQSO, merges and enriches the spots once, and pushes them to the apps; it also feeds the alerts within seconds instead of every minute.

## Components

```
                        ┌─────────────────────────── Coolify (one Docker Compose) ───────────────────────────┐
DX cluster nodes ──────►│ server (.NET 11)                                                                    │
HamQTH, DX Summit ─────►│   sources → IngestSpots → Postgres (dx_spots, 7 days)                               │
POTA, SOTA, WWFF ──────►│                        └→ Mosquitto (MQTT news) ◄── mosquitto-go-auth ── /mqtt/*    │
                        │   GET /v1/spots (lists)  POST /v1/dx/spots (send, telnet as the user)  GET /health  │
                        │   /v1/proxy/{service} (web app → QRZ, eQSL, SOTA… without CORS)                     │
                        │   GET /v1/rbn/{call} (SSE, coverage test; one RBN telnet, always open)              │
                        │   GET /v1/rbn/skimmers (who listens on a band; RBN node list, activity 48 h)        │
                        │   GET /v1/psk/{call} (SSE, who hears me now; one PSK Reporter MQTT, memory only)    │
                        └──────────┬──────────────────────────────┬───────────────────────────────────────────┘
                                   │ alert_spots (secret key)     │ wss://spot.hamqso.app/mqtt, https://spot.hamqso.app/v1/spots
                                   ▼                              ▼
                     Supabase: US states, match_alert_spots,    HamQSO apps
                     push (FCM), statistics
```

| Container | Image | Role |
|---|---|---|
| `server` | this repo (`Dockerfile`) | sources, ingestion, archive, publishing, REST API, spot sending, CORS proxy, RBN and PSK Reporter streams, broker auth backend, health |
| `postgres` | `postgres:17-alpine` | the archive (`dx_spots`), 7 days; the RBN node list (`rbn_nodes`) and the skimmers' activity (`rbn_skimmer_activity`, 48 hours); volume `postgres-data` |
| `mosquitto` | `deploy/mosquitto/Dockerfile` (`iegomez/mosquitto-go-auth` + config) | MQTT broker for the apps; no persistence |

## Code layout (clean architecture)

| Project | Contains | Depends on |
|---|---|---|
| `HamQso.Spots.Domain` | `Spot`, bands, band plan and mode, DXCC by prefix, base callsign (shared cases with the app and the backend), duplicate rule, the spot on a frequency (`SpotOnFrequency`, shared cases with the app), enrichment, topics, the DX line a user may send and the telnet login (`Spotting/`), the RBN rules of F71 (`Rbn/`: the RBN line, where a skimmer is, which skimmers listen; `Geo/Maidenhead`). Pure functions only | nothing |
| `HamQso.Spots.Application` | Ports (`ISpotSource`, `ISpotStore`, `ISpotReader`, `ISpotPublisher`, `IAlertNotifier`, `ITokenValidator`, `ISourceHealth`, `IProfileReader`, `IClusterSender`, `IUpstreamProxy`, `IRbnFeed`, `IRbnNodeSource`, `IRbnNodeStore`, `IRbnActivityStore`, `IPskFeed`, `IPskListener`), use cases (`IngestSpots`, `GetSpots`, `GetSpotOnFrequency`, `SendDxSpot`, `ForwardToUpstream`, `WatchRbn`, `RefreshRbnNodes`, `RecordSkimmerActivity`, `GetListeningSkimmers`, `LocateSkimmer`, `WatchPsk`), in-memory dedup, sliding-window limits (`Limits/`), broker access rules, health registry | Domain |
| `HamQso.Spots.Infrastructure` | Adapters: telnet and HTTP sources, Postgres store, MQTT publisher, Supabase alerts notifier, JWT validator, Supabase profile reader, telnet sender (`Sending/`), proxy allowlist and forwarding (`Proxy/`), shared RBN telnet feed, RBN node list page and RBN tables (`Rbn/`), the PSK Reporter MQTT feed (`PskReporter/`) | Application |
| `HamQso.Spots.Host` | Composition root, background workers, CORS, endpoints (`/health`, `/v1/spots`, `/v1/spots/on-frequency`, `/v1/references/catalog`, `/v1/dx/spots`, `/v1/proxy/*`, `/v1/rbn/*`, `/v1/psk/*`, `/mqtt/*`) | Application, Infrastructure |

## Sources

Every source implements `ISpotSource` and does not know the others; the Host starts all the enabled ones the same way (`SpotSourceFactory`) and restarts a source that fails, 10 s later.

| Source | How | Default interval |
|---|---|---|
| DX cluster nodes | Telnet (DXSpider format), one connection per node, login `N0CALL-87`, `sh/dx 50` backlog after login; a node silent for 5 min is reconnected; exponential backoff up to 2 min. Telnet negotiation is refused | live |
| HamQTH | `https://www.hamqth.com/api/v2/spots?limit=200` (HamQTH asks for at most one request every 15 s) | 15 s |
| DX Summit | `https://www.dxsummit.fi/api/v1/spots?limit=100` | 30 s |
| POTA | `https://api.pota.app/spot/activator` | 30 s |
| SOTA | `https://api-db2.sota.org.uk/api/spots/epoch` every interval; the list `https://api-db2.sota.org.uk/api/spots/50/all/all` only when the epoch differs from the one of the last list read (SOTA's rule). `TEST` spots dropped; a `QRT` spot is kept with `qrt: true` (at 0 kHz when it has no frequency, as SOTAwatch often sends it) and never alerted (B29) | 1 min (the minimum: a shorter interval stops the server at start) |
| WWFF | `https://spots.wwff.co/static/spots.json`; spots with `QRT` in the remarks dropped (`QrtComment`) | 1 min |

Only SOTA gets the User-Agent `HamQSO/1.0 (IU4VRB; +https://hamqso.app)`: it asked for the app name and a callsign (B26; `SotaFeed.AppUserAgent`, the feed's `IPolledFeed.UserAgent`). Every other feed asks with no User-Agent and nothing else that says HamQSO or us (B361, see [Outside services](#outside-services-nothing-that-says-hamqso-b361)). A feed with an epoch (`IPolledFeed.EpochUrl`, today only SOTA) reports ok when the epoch is unchanged and sends no batch; when the epoch does not answer the list is not asked and the feed reports failing.

Telnet nodes enabled in production: DXFun (EA4RCH-5), IZ8MBW-6; IK5PWJ-6 removed on 01/12/2026 (always failing on the server); DA0BCC-7 (disabled on 30/10/2026: always failing on the server), EA4URE-2 and PI4CC are configured but disabled (spares). Nodes and intervals are configuration, not code.

Parsers are pure functions (`Parse(body, now)`); a malformed row is skipped, the rest of the answer goes on. A telnet `DX de` line carries only `HHMM`: it is taken as today UTC, or yesterday if that is more than 5 minutes in the future (`Spot.FutureTolerance`).

## Ingestion (`IngestSpots`)

One batch at a time, whatever the source:

1. **Enrich** (`SpotEnrichment`): band from the frequency; DXCC and continent from the callsign prefix (unless the source gives them, as HamQTH does); mode.
2. **Merge duplicates** (`InMemorySpotDeduplicator`, rule in `DuplicateRule`):
   - DX: same callsign, same kHz rounded, at most 10 minutes apart → one spot. Feeds and spotters are joined; a mode reported by a source wins over a band plan guess.
   - xOTA: the same activation on the same band, at any distance in time: the key is `CALL_REFERENCE_BAND` (set by the enrichment). The newer spot wins (frequency, mode, time, comment); an older one changes nothing. Another band is another spot. Before this rule every respot had a new POTA id: the 200 latest POTA spots were 66 activations of the last 7 minutes.
   - Outcome: new, merged (something added or newer), or unchanged (dropped).
   - RBN (F183): one spot per RBN episode (`RbnAggregate`, below); a newer snapshot replaces the stored one. Not a respot: its new skimmers are not people.
   - Memory forgets DX and RBN spots after 20 minutes and xOTA spots after 6 hours (as long as Supabase keeps alerted keys in `processed_spots`, so a respot of the same activation never triggers the normal alerts again, only the F101 respot rows, and the same activation the next day does). At startup the last 6 hours are reloaded from the archive, so a restart neither republishes nor re-alerts.
3. **Save** new and merged spots in Postgres; every save gets the next `seq` (sequence `dx_spots_seq_counter`), also on update. The save only happens for a newer spot, or the same moment with something changed: an identical or older one (SOTA resends its last 50 spots, POTA the latest of every activation) changes nothing and gets no seq, so it is not published again.
4. **Publish** the saved spots on their topics (`spots/dx/<band>/<mode>`, `spots/<program>`), only after the save: a spot without seq is never published.
5. **Alert** (`AlertableSpots`): new spots at most 15 minutes old (a telnet backlog after a reconnection never alerts) and not QRT (`Spot.IsQrt`: the source says so or `QRT` is a word in the comment, as in the app, F285) go to Supabase with `respot: false`. With them, in the same call, the **respots** (F101 "Quando ti spottano"): a merged duplicate that brought a spotter the spot did not have (DX: added to the union; xOTA: the newer spot with another spotter) sends one row per new spotter, with `respot: true`, the same `spot_key` as the stored spot, `spotter` = the new one (F183: never for a skimmer `-#`, from any source: a skimmer is not a person), `spot_time` and `comment` of the incoming spot. Same filters: not QRT, at most 15 minutes old. The same spotter again sends nothing.

Step 5 only puts the alerts in a queue (`AlertQueue`): neither a slow archive nor a silent broker holds the alerts back (bug B21), and a slow or failing Supabase never holds the spots back (B533, see [Alerts](#alerts)).

A batch the archive did not take waits in memory and is saved again with the next batches, then published: every group whose wait is over (from 10 s to 1 minute), until one fails. A group that fails is split in two, so a spot Postgres refuses does not hold the others. The dedup already knows its spots, so an identical copy would never bring them back. It waits as long as the dedup remembers the spot (20 minutes or 6 hours), at most 5,000 spots; a newer version of the same spot takes its place (B533).

### Mode

The DX cluster has no mode field. The mode is, in this order: the one decoded by an RBN skimmer (spotter ending with `-#`, comment like `CW 12 dB`); the one written in the comment as a whole word (CW first, then digital, then phone, as Wavelog); otherwise the band plan of the station's IARU region (FT8/FT4/JS8 calling windows; in a shared segment the use a plan names and that prevails on the air, where only the digital family is known, `mode_category` `digital` and an empty mode; otherwise no mode: B648). A QSO gets only what the plan itself says (`BandPlanMode`), never a prevailing use. Same rules as the app and the backend: the shared cases of `band_plan_cases.json` (`cases` and `plan_cases`) (a copy is in the tests) must pass in all three.

`mode_category`: `cw`; `phone` for SSB, USB, LSB, AM, FM, DV, DMR, C4FM, D-STAR, Fusion; `digital` for FT8, FT4, RTTY, PSK, JS8, SSTV, WSPR and the other data modes.

## Archive

Table `dx_spots`, primary key `(program, spot_key)` (F183: `skimmers jsonb`, `speed`, `speed_unit` for RBN spots), with `seq` (from a sequence, so unique and growing; indexed, without a unique constraint), indexes on `seq`, `spot_time`, `(program, spot_time desc)`, `(callsign, spot_time desc)`. The schema (`Postgres/Schema.sql`) is applied at every startup and is idempotent; it upgraded the first production table (without `seq`) in place, and removed the xOTA rows keyed by the program's own id when the activation key came. A worker deletes rows older than 7 days every hour, RBN spots older than 24 hours (`SpotRetention`, F183). No backup on purpose: 7 days of spots refill on their own.

Saves come one batch at a time, so a reader never sees a seq whose earlier seqs are not committed yet; the REST lists read the current seq and the rows in one repeatable-read transaction.

## Publishing and lists

- MQTT: QoS 1, not retained, `{"seq", "full": false, "spots"}`; the publisher connects with a 5 s timeout and, after a failure, tries again at most every 10 s (publishes fail fast in between).
- REST `GET /v1/spots` (`GetSpots`): latest 200 of the filter, each station once per kHz in `dx` and `rbn` (B648: `DuplicateRule.ListKey`; 400 rows read, up to 1600 when many repeat), or the changes since `since_seq`, or the current list if the changes are more than 200. Read from Postgres at every request. The filters of the DX list (B633) are in the query, before the limit of 200: filtering the 200 in the app made spots disappear when a mode was added. The areas of the station and of who heard it (`dx_areas`, `heard_from`: `{EU,Z15,D248}`, `SpotAreas`) are written at every save, from the app's cty table (`Data/cty_areas.json`, the backend's file); the rows saved before the columns existed are filled once after the start (`SpotAreasBackfillWorker`: 500 at a time, newest first, same `seq`, nothing sent again). No index on them, the query walks `(program, spot_time desc)` until it has them.
- REST `GET /v1/spots/on-frequency` (F88, `GetSpotOnFrequency`): one query per request, `spot_time between now - 10 min and now + 5 min and frequency_khz between khz ± 3.3`, through the index `dx_spots_spot_time` (a few hundred rows of the 7-day archive; no index added, a test checks the plan with 200,000 rows). The radius is `SpotOnFrequency.CandidateRadiusKhz`, the farthest a spot can be and still answer: a FT8 spot at the top of its calling window (dial + 3.2) with the request 0.1 below the dial. A range and not the band of the request, so that a request near a band edge still sees a spot just outside it and spots without a band. The rule in the Domain then leaves out QRT spots (the flag or the comment, `QrtComment`, as the app's `commentSaysQrt`) and chooses; the app keeps the same tolerances, calling dials and QRT comments (`on_frequency_cases.json`). The 5 minutes ahead are `Spot.FutureTolerance`, the same margin of the telnet lines. A QRT on another frequency is not read: known limit, see [protocol.md](protocol.md#rest-get-v1spotson-frequency-who-is-on-this-frequency). The frequency is only a query parameter: not stored, and the request line is never logged (`Microsoft.AspNetCore` at `Warning`, see [the proxy](#the-proxy-nothing-kept-nothing-logged); a Host test fails if it reaches the log).

The full contract for clients is in [protocol.md](protocol.md).

## Alerts

`SupabaseAlertNotifier` (official C# client `Supabase.Functions`) posts new spots and respots (F101) to the edge function `alert_spots` of `ham_qso_supabase`, with the project secret key. The function (`@supabase/server`, `auth: 'secret:*'`) runs the same pipeline as the old `match_alerts` cron: US states (DX by FCC licence, POTA from the park location, SOTA from the summit), `match_alert_spots` (matching, anti-spam, history), FCM pushes, anonymous statistics. The cron `match-alerts` is disabled since 27/10/2026 and can be turned back on as a fallback ([operations.md](operations.md)).

`AlertWorker` empties `AlertQueue` every second, one call at a time with at most 500 rows. A group that fails, for an error or a timeout, is sent again whole after 1, 2, 4 and 5 minutes (5 attempts), while the other groups go on (B533). An alert older than 15 minutes is dropped, and the queue holds at most 5,000. The queue is in memory: a restart loses it. No push goes out twice when a call worked but its answer was lost: Supabase remembers the alerted keys for 6 hours (`processed_spots`), and the 30-minute anti-spam covers the respots. That one has no unique index, so two attempts must not overlap: that is what the first wait is for. A call is given up after 10 s (B532) and sent again 70 s after its start; of 103,000 calls in 8 days (December 2026) 7 lasted more than 10 s and one more than 70 s (94 s).

The public keys that check the access tokens have a limit of 5 s (B532). The broker check and the REST endpoints share one `SupabaseJwtValidator`, so the same keys (B538). If Supabase is silent it keeps the keys it has and asks again a minute after the call ended, so who waited for that call does not start another. The call goes on when the caller gives up. Mosquitto waits 7 s (`auth_opt_http_timeout`), longer than the keys' limit, so with keys in memory the access that started the call is accepted. Without any key (a server just started) every token is refused until Supabase answers, with two calls in a row (10 s) about once a minute; after a failed start it can take up to a minute more to see that Supabase is back.

## Sending spots for the web app

A browser cannot open telnet, so the web app sends its DX spots through the server (`POST /v1/dx/spots`, contract in [protocol.md](protocol.md)); the phones keep their own telnet. `SendDxSpot`:

1. checks the line (`DxSpotLine`: one `DX <kHz.d> <call> <text>` line of printable ASCII, nothing else) and the SSID (1–99);
2. counts the attempt for the user (`SpotRateLimiter`, in memory: a restart forgets the counts): 3 a minute and 20 an hour;
3. reads the callsign of the user's profile (`SupabaseProfileReader`: PostgREST `profiles?id=eq.<sub>&select=callsign` with the secret key, since profiles are private) and checks it again against the profile pattern (`ClusterLogin`);
4. counts the spot against the server budget, 60 a minute for all users: last, so only spots that passed every check use it (failed or refused attempts cannot starve everyone); a refusal here still counts for the user;
5. sends it as `<CALLSIGN>-<ssid>` (`TelnetClusterSender`), logging user, login, line and outcome.

Anonymous users (`is_anonymous` in the token) and reader projects are refused by the endpoint before all this. The telnet session refuses to write any line with a control character or a byte above `0x7E` (last guard against a second command or telnet bytes).

`TelnetClusterSender` mirrors the app's `OnDemandTelnetSender`: one session per user (`ClusterSendSession`, login dialogue in `ClusterSendDialogue`: the prompt or a 4 s fallback, an empty password if asked, ready after 2 s of silence), reused by the next spots of that user, replaced when the login changes (another SSID), closed 3 minutes after the last spot; a login is held by one user at a time (another user gets the generic `503 busy`, which does not reveal that the login is in use, until that session closes when idle); spots of one user go one at a time. At most 50 sessions: a new one beyond them closes the least recently used session that is not sending, and is refused (`busy`) only when all are sending. Once a spot has started it follows its own timeouts (15 s login, 2 s reply window), not the HTTP request, and an open session always gets its idle timer, whatever happened. The node's lines in the 2 s after the command are returned, spots excluded. The confirmation is the echo in the spot list, as on the phone. Node and timings are configuration (`DxSend`), default DXFun as the app.

### Accepted trade-off: the callsign is not verified

The login is the callsign of the user's profile, and nobody checks that the callsign belongs to the user: a signed-in user can write any callsign in the profile and spot with it. This is accepted (Elia, F58): the phone app already logs in to the cluster by telnet with whatever callsign the user typed, as every cluster client does, and DX cluster nodes do not verify callsigns either. The server does not make it worse, and limits what one account can do with it:

- spots only from signed-in accounts (no anonymous users), the callsign checked against the profile pattern, one DX line only;
- 3 spots a minute and 20 an hour per account, 60 a minute for the server, every send logged with the user id (the account behind a misuse can be found and removed);
- one session per account and one account per login at a time.

There is **no limit per callsign** on purpose: since callsigns are not verified, a limit per callsign would let anyone use up a real station's budget by writing its callsign in their profile (griefing). A per-callsign rule can come back only together with callsign verification.

## RBN spots in the cluster (F183)

`RbnClusterSource` is one more source (`RBN` in `/health`), only where the RBN feed is always open (production, `Rbn:AlwaysOn`): it reads the shared RBN telnet feed and gives the lines to `RbnAggregate` (`Domain/Rbn`). Only `CQ` lines in CW or RTTY on an amateur band count (no FT8: the digital skimmers would flood the list). A station on the same whole kHz is one **episode** while skimmers keep hearing it; a silence of more than 10 minutes ends it. An episode becomes a spot (program `rbn`) when **at least 2 skimmers** heard it; every 30 s the episodes that changed are sent again as a batch (same `spot_key`, the skimmers with their best SNR and continent, the last speed), through the same ingestion as every other source. So an RBN spot alerts once, when the second skimmer hears it; later snapshots only update it. `SpotOnFrequency` (F88) ignores RBN spots. Topic `spots/rbn/<band>/<mode>`; kept 24 hours.

## The RBN for the coverage test

The coverage test (Pro) listens to the Reverse Beacon Network for the user's station. Since F71 the phone no longer opens the RBN telnet itself (one connection for all of HamQSO, plan F71 decision 19): phone and web read `GET /v1/rbn/{callsign}?v=2`; the web app already out still reads v1 ([protocol.md](protocol.md#stream-get-v1rbncallsign-the-coverage-test)). The forecast of the test (Supabase `coverage_forecast`) asks `GET /v1/rbn/skimmers` which skimmers were listening on the band.

```
telnet.reversebeacon.net:7000 ──► RbnTelnetFeed (one connection, as N0CALL-87)
                                      ├─► RecordSkimmerActivity ──► rbn_skimmer_activity (skimmer, band, minute; 48 h)
                                      └─► WatchRbn ──► GET /v1/rbn/{call} (v1 raw line, v2 JSON with the skimmer's position)
reversebeacon.net/cont_includes/status.php?t=skt ──► RefreshRbnNodes (every 30 min) ──► rbn_nodes + RbnNodeCatalog
GET /v1/rbn/skimmers ◄── GetListeningSkimmers (activity + LocateSkimmer + feed state + node list state)
```

- `RbnTelnetFeed`: **one** telnet connection for every listener of the server, logged in with the server's callsign (`Rbn:Callsign`, the same `N0CALL-87` as the cluster sources), reopened with exponential backoff (up to 2 min) when it drops or is silent for 2 minutes. Telnet decoding, line splitting and the login prompt are the ones of the cluster sources. Every spot line goes to every listener through its own bounded queue (1000 lines, oldest dropped), so a slow client never slows the others. RBN sends the whole world, several lines a second: the feed does not filter, the listeners do. Each line is read once (`Domain/Rbn/RbnSpotLine`, the app's pattern) and stamped with its arrival time.
- **Always open** (F71, `Rbn:AlwaysOn`, on in production, off in `Development`): `RbnWorker` is a listener that never leaves, so the connection never closes; without it the connection opens with the first listener and closes 1 minute after the last (as before F71).
- **State** of the feed, for the clients and `/health` (`rbn`): `down` (no connection yet, stopped, or reconnecting for more than 5 minutes), `up` (from the first spot of a session), `reconnecting` (the session dropped).
- **Skimmer activity** (`RecordSkimmerActivity`): every spot is counted per skimmer (call without `-#`), band (`Bands.Of`) and minute of arrival, with the time of the last one, and added to `rbn_skimmer_activity` every 30 s (`Rbn:ActivityFlush`; counts not saved wait for the next flush). `RetentionWorker` deletes rows older than 48 hours every hour.
- **Listening** (`Domain/Rbn/SkimmerActivity`, the only place of the rule): a skimmer listens on a band if it sent at least one spot there from 10 minutes before the start of the test to its end (minute granularity: the minute of the window's start counts whole). Without a test: the last 10 minutes.
- **Node list** (`RefreshRbnNodes`, every 30 minutes, `Rbn:NodesInterval`): the HTML piece behind reversebeacon.net/nodes (not an API, about 313 KB, 350 nodes on 07/11/2026), read by `RbnNodeListParser`: call, bands, the locator its owner wrote, online, last seen. The page is not ours: every value is checked, a row that does not fit is left out, the body is capped at 4 MB. A good read replaces `rbn_nodes` and the in-memory `RbnNodeCatalog`; a page with no good row (format changed), or a site that does not answer, leaves the last good read in place and reports `rbn_nodes` failing. The list is `stale` for the clients when the last good read is older than 2 hours, when there is none, or when the last read found the format changed. Saved in Postgres so a restart does not start without positions.
- **Position of a skimmer** (`Domain/Rbn/SkimmerPosition`, the only place of the rule): the centre of the valid 6-character locator of its node, else the centre of its DXCC entity (`Data/dxcc_centers.json`, from the app's cty.csv via the site's `data/dxcc.json`, `scripts/build_dxcc_centers.py`); two decimals. DXCC and continent come from the call (`Dxcc`), not from the node list (RBN's own entity ids are not ADIF).
- `WatchRbn`: keeps the lines whose base call equals the asked one (`Callsign.Base`, the app's `baseCallsign`, tested on the shared `base_callsign_cases.json`), at most 2 streams per user, and for anonymous users (free to create) 4 per client address and 300 on the server; for v2 it describes each spot (`RbnSpotEvent`) with the skimmer's position.
- The stream endpoint: v1 signed-in users only, v2 anonymous users too (RBN spots are public and the call is in the path); token in the `Authorization` header only (a token in the URL would end up in logs and histories), a `: ping` every 15 s, at most 15 minutes per stream, v2 adds `event: status` when the feed changes state. Logged: user, callsign, version, number of lines, why it ended.
- RBN terms: no written terms for the telnet or the data; Elia writes to RBN for an app that is paid (F71 note, "Fonti dei dati" 4). The node list is read at most every 30 minutes, with no User-Agent (B361).

## PSK Reporter: one connection, two listeners (F107, F346)

```
mqtt.pskreporter.info (TLS) ──► PskReporterFeed (one connection, only the topics of the callsigns wanted)
                                    ├─► ProtectionCollector (F107: the protected callsigns)
                                    └─► PskHearings (F346: the callsigns with an open stream) ──► WatchPsk ──► GET /v1/psk/{call}
```

- `PskReporterFeed` knows its listeners only as `IPskListener`: which callsigns each wants, and the reports offered to all of them. `PskReporterWorker` runs it when at least one listener is on (`Protection:PskReporterEnabled` with the Supabase key, `PskReporter:Enabled` without any secret).
- **Subscriptions** (`PskTopics`): each callsign and its suffixes, never the whole feed; looked at every 10 s and at once when a stream opens. At most `Protection:PskReporterMaxCallsigns` callsigns, **the protected ones first**; a callsign left out has its feed `down`.
- `PskHearings` (memory only, nothing in the database): the hearings of the last 60 minutes by `heard_at`, the latest of each listening station, at most 200 stations per callsign; a report older than the one known does not replace it. A callsign is followed from the first stream to 60 minutes after the last one closes (at most 5000 without a stream, the ones closed longest ago go first).
- `PskHearing.Of` is the only place that decides what is a hearing: no CW, no phone, no missing mode, not the station itself; `heard_at` is the report's `t`, or the arrival when missing or later than it.
- `ProtectedCallsignAccess`: a protected callsign only for the account whose profile has it. If the profile cannot be read, or the protected callsigns were never read since the start (`ProtectedCallsignRegistry.HasLoaded`), the answer is "try again" (429 `busy`), for every callsign: never open by mistake. Open streams are checked again at every change of the protected callsigns (`WaitUntilRefusedAsync`) and closed when no longer allowed; opening again gets the 403. Without the protection configured (a local run) nothing is protected.
- **Shared with the RBN stream**: `StreamPlaces` (how many streams), `SseWriter` (events, ping, state, time limit), `FeedStateTracker` (`up`, `reconnecting`, `down` after 5 minutes). A stream of `/v1/psk` is not a coverage test: it does not count as the owner transmitting (B372).

## Outside services: nothing that says HamQSO (B361)

Rule of Elia (09/12/2026): what the server sends to a service that is not ours says nothing of HamQSO or of us: no User-Agent of ours, no `appcontact`, no callsign of Elia, no hamqso.app. The only exception is **SOTA**, which asked for the app name and a callsign (B26).

- **HTTP**: every client that calls outside (the spot feeds, the RBN node list, the national registers of F154, the open data of F257) has no default header and is registered with `.AsOutbound()`, which puts it on `OutboundHttp.CreateHandler` (`Infrastructure/Http`): no cookies, no trace headers (`traceparent`). Only the SOTA feed adds its User-Agent.
- **A service that refuses requests without a User-Agent** gets `OutboundHttp.GenericUserAgent`, the one of a common browser (Chrome on Windows), never empty and never ours. Today only the MIC register of Japan (CloudFront answers 403 without a `Mozilla` agent; checked on 09/12/2026: every other source answers the same with no User-Agent).
- **Telnet**: the spot nodes and the RBN are logged in as `N0CALL-87` (`Telnet:Callsign`, `Rbn:Callsign`), not a callsign of ours. Sending a spot logs in as the user's own callsign (`/v1/dx/spots`): the user's own data, sent by the user.
- **MQTT** to PSKReporter (F107, F346): a random client id, new at every connection, no account; only the callsigns in the topics.
- **The proxy** (`/v1/proxy`) adds nothing of the server: it forwards the user's own request, only the allowed headers, and is `.AsOutbound()` too (no cookies, no `traceparent`; B369). The app's `X-HamQSO-User-Agent` (`HamQSO/<version> (<CALL>)`, sent today only for Club Log, F240) never goes out as it is: the service gets `OutboundHttp.GenericUserAgent` followed by the user's callsign, `(<CALL>)`, so no app name, no hamqso.app (B369, Elia: Club Log knows the app from its API key; the user's callsign and key stay). Without that header the client's own `User-Agent` (the browser's) goes out as it is.
- A Host test (`FeedClientsTests`) checks the headers and the handler of every one of these clients as the Host registers them, SOTA included. A second one (`OutboundSourceGuardTests`) reads the source: a User-Agent, From or Referrer header, or `IU4VRB`/`hamqso.app`/`appcontact`, may only be in the allowed files (SOTA, the feed factory, `OutboundHttp`, the MIC register, the proxy), and every `AddHttpClient` is `.AsOutbound()` unless it calls only our Supabase (the proxy included, B369).

## The proxy: nothing kept, nothing logged

On the phone the app talks to QRZ Logbook, eQSL, HRDLog, SOTA (SSO, SOTAwatch, sotadata), hamqsl.com, country-files.com and Club Log directly; the credentials (QRZ API key, eQSL and HRDLog passwords, SOTA token, Club Log token) stay on the device. Those services send no CORS headers (Club Log does, but a browser cannot set its User-Agent), so in a browser the web app must go through the server (F58 decision 16): `ANY /v1/proxy/{service}/{path}`, contract in [protocol.md](protocol.md#rest-the-proxy-v1proxy).

`ForwardToUpstream` (use case: per-user limit, the log line) → `UpstreamProxy` (allowlist, forwarding) → the service. The rule: **the server passes the request on and keeps nothing**.

- Credentials travel in the query (QRZ `KEY=`, eQSL `password=`), in the body or in `Authorization`. The server never writes them anywhere: no store, no cache, and **no log of path, query, headers or bodies**. The only log line is `Proxy <user> <service> <method> -> <status> in <ms> ms, <up> B up, <down> B down`.
- How the rule is kept: the forwarding `HttpClient` has no loggers (`RemoveAllLoggers`), because its request lines carry the full address with the query; `Microsoft.AspNetCore` logs stay at `Warning` (at `Information` and below the request line, with the query, is logged); errors of the service are logged by their kind (`UpstreamTimeout`), never by their exception message (which may hold the address). A Host test sends secrets through the proxy and fails if any of them is in the log.
- Why: these are the user's accounts on other services. Keeping or logging them would make the server a place to steal them from, and the app's privacy promise ("credentials stay on your device") must stay true on the web: they only pass through.
- Only the listed hosts, in code, not configuration: the proxy cannot be turned into an open relay. The path cannot change the host; redirects are followed only on the same host; only `Content-Type`, `Accept`, `Authorization`, `User-Agent` go out (no cookies: the server has no session with the services); only status, `Content-Type` and body come back.
- Anonymous HamQSO users may use it: the app runs on an anonymous Supabase session until the user signs in, and propagation, SOTA summits and the integrations need no HamQSO account. Its own token travels in `X-HamQSO-Auth` because `Authorization` belongs to the service. Bodies up to 10 MB, 30 s.
- Limits, counted after the token check (`ProxyRateLimiter`, in memory): 120 calls a minute per user, 300 per client address (`AddressKey`: IPv4 by address, an IPv4-mapped IPv6 as its IPv4, native IPv6 by its /64, since one home or phone usually has a whole /64), and a server budget in two parts, 2000 a minute for users with an account and 1000 for anonymous users (`503 busy`), so anonymous traffic cannot starve accounts. The client address is the connection's, or, when the connection comes from a trusted proxy (`ForwardedHeaders:TrustedNetworks`, by default the private ranges: the server's ports are only exposed in the Docker network, where Traefik is), the last `X-Forwarded-For` entry, the one Traefik wrote; earlier entries are the client's word and are ignored. The address only counts for its limit and is never logged.

### Accepted trade-off: anonymous users on the proxy

Anyone can get an anonymous Supabase token, so for the proxy the token proves little: a user limit alone could be dodged with a new anonymous user per call. Requiring an account was refused (the app works without one), so the protection is the address limit (300 a minute, about 2.5 times one user's) and the server budget, split so that anonymous calls (1000 a minute) never use the accounts' share (2000), on top of the fixed allowlist and the size and time limits: at worst someone uses the server to make a few thousand calls a minute to the eight services, with their own credentials and visible to those services as coming from the server.

Remaining trade-offs, accepted (Elia, F58: no more hardening rounds on the proxy):

- Users behind one address (a club, a mobile carrier NAT, a whole IPv6 /64) share its 300 calls a minute.
- Someone with many addresses (many IPv4s or many /64s) gets more, up to the anonymous budget; when it is used up, every anonymous user waits a minute (accounts are not affected), and the same for accounts among themselves.
- An account is easy to make (Apple, Google): a determined abuser can move to the accounts' budget, at the cost of tying the calls to an account that can be removed.
- The limits live in memory: a restart resets them.
- If misuse shows up in the log (many calls of one service), the next step is an account for the heavy services, not more machinery here.

## Reference catalog (F53.3)

The apps keep the world reference catalog offline (search, "near you" and names in the field). Supabase is on the Free plan (5 GB of traffic a month), so the file comes from here: `ReferenceCatalogWorker` asks `RefreshReferenceCatalog` at start and every 6 hours; the file is rebuilt only when it is older than 7 days, reading every active row of `xota_references` with the secret key (`SupabaseReferenceCatalogSource`, PostgREST pages of 1,000 after the last code), written by `ReferenceCatalogFormat` (gzip of a tab-separated text, ETag from the references only) and kept in Postgres (`reference_catalog`, one row, `PostgresReferenceCatalogStore`) so a restart serves it at once. A failed or short read (fewer than 100,000 references) keeps the file there is. Served by `GET /v1/references/catalog` ([protocol.md](protocol.md)). Without the secret key (a local run) there is no catalog: `503`.

## Callsign directory (F154)

`callsign_directory` holds who is behind a callsign (name, city, region, postcode, locator, club, licence expiry), one row per base callsign, filled from the **national public licence registers** only (no callbook). Every register is one `ICallsignRegistryProvider` (port in Application; implementations in `Infrastructure/CallsignDirectory/Registries`, deriving from `CallsignRegistryProvider`: HTTP client, temporary-file downloads, zip members, lines; `RegistryText` for code pages and quoted rows, `RegistryPdf` for the PDF registers). The array is the DI registration (`AddCallsignDirectory`): a new country is one class and one line.

`CallsignDirectoryWorker` asks `RefreshCallsignDirectory` at start and every 6 hours; a register is read again only when its last successful import (`callsign_registry_runs`) is a week old, so each register is imported once a week, also across restarts. Each provider goes on its own: one that fails is logged and recorded, the others run. Rows go through `RegistryEntries.Normalize` (Domain: base callsign, DXCC, trimmed texts, masked values dropped, valid locators only, expired licences dropped), then `PostgresCallsignDirectoryStore` streams them with binary COPY into a temporary table and merges in one transaction: one row per callsign (first value of each field in register order), the register's callsigns not seen in this import deleted. A read with fewer callsigns than the provider's `MinimumEntries` changes nothing. A callsign listed by two registers stays with the one that imported it, as long as that one keeps seeing it (14 days): the two never take the row from each other every week. A register still running after an hour is stopped and recorded as failed (a server that stops sending must not hold the others). Street addresses are never read; positions are only locators the register gives, never estimates.

| Id | Country | Source | Callsigns (21/11/2026) |
|---|---|---|---|
| `fcc` | USA | FCC ULS weekly dump `l_amat.zip` (public domain) | 738,108 (84,012 "active" licences already expired, in the grace period, are dropped) |
| `mic` | Japan | MIC Web-API, 32 pages 5 s apart; private names are masked (attribution required where shown) | 302,104 |
| `bnetza` | Germany | BNetzA Rufzeichenliste (PDF; relays and beacons skipped) | 68,619 |
| `anatel` | Brazil | Anatel open data, only the radioamador member read with HTTP Range | 35,370 |
| `uke` | Poland | UKE CSV exports (individuals without names, clubs) | 18,289 |
| `subtel` | Chile | SUBTEL monthly PDFs, followed from the page | 12,010 |
| `traficom` | Finland | Traficom e-service form download (callsigns only) | 7,165 |
| `nkom` | Norway | Nkom CSV, followed from the page (code page 865) | 7,300 |
| `ctu` | Czech Rep. | ČTÚ CSV export (callsigns and expiry) | 5,171 |
| `akos` | Slovenia | AKOS JSON export (callsigns and expiry) | 3,958 |
| `nmhh` | Hungary | NMHH call sign book (SpreadsheetML) | 3,129 |

Not used (Elia, 21/11/2026): Canada (commercial reuse needs permission), Austria (amateur radio purposes only), Australia (private holders may not be shown), New Zealand (key, in-house use), United Kingdom (not verified), Malaysia (web pages only).

## Open data of the stations (F257)

Four public sources, kept in Postgres and served by `GET /v1/stations` ([protocol.md](protocol.md)). The requests carry no header at all (own `HttpClient`, no User-Agent, no `appcontact`): nothing says HamQSO (Elia; the same rule as every outside call, B361). Rules in `Domain/StationSources` (`StationRules.cs`), use cases in `Application/StationSources`, downloads, parsers and the store in `Infrastructure/StationSources`.

| Source | Table | How | When |
|---|---|---|---|
| ARRL LoTW user list (`lotw-user-activity.csv`, callsign and last upload) | `station_lotw` | whole list, binary COPY into a temporary table and merged in one transaction; `If-None-Match` with the last ETag (304: nothing to do) | once a day after 03:15 UTC |
| eQSL AG list (`AGMemberListDated.txt`) | `station_eqsl_ag` | as LoTW | once a day after 03:30 UTC |
| PSKReporter (`retrieve.pskreporter.info/query?flowStartSeconds=-360&rronly=0`: the active receivers and the senders' locators of the last 6 minutes) | `station_psk` (callsign, locator, seen) | upsert; the same callsign and locator is written again only after 24 hours | every 5 minutes from the server start plus 0-30 s at random (never on the clock); after 3 errors in a row 15, then 30. The MQTT feed of F107 is another thing and does not count |
| POTA profile (`api.pota.app/stats/user/<call>`, 404 = not a POTA user) | `station_pota` | one callsign at a time from a queue (`PotaQueue`, 1000 at most) filled by the lookups whose profile is missing or old (7 days, 30 when POTA has none), at most 50 new callsigns a UTC day per user so that one user cannot spend the daily budget (in memory, reset at a restart); the base callsign is asked | one call every 2 s, at most 500 a UTC day (then a 10-minute pause until the next day); a callsign that fails 3 times leaves the queue |

`StationSourcesWorker` checks the two lists every 15 minutes (`DailySchedule`: due once a day from its slot, a failure retried after an hour, at most 3 tries a day) and at 04:00 UTC deletes PSKReporter and POTA rows older than 90 days. A list with too few rows (LoTW under 100,000, eQSL under 50,000) changes nothing and is recorded as a failure. State per source in `station_source_runs` (`etag`, `last_success_at`, `last_error_at`, `last_error`, `row_count`). Everything only with `Stations:Enabled` (off in Development); `GET /v1/stations` reads the tables always.

## Access control

- **Apps** connect to Mosquitto with the Supabase access token as password. `mosquitto-go-auth` (HTTP backend) asks the server: `POST /mqtt/user` (who may connect), `/mqtt/acl` (who may read or write a topic), `/mqtt/superuser` (always no).
- **Rules** (`MqttAccess`): a valid Supabase token may read and subscribe `spots/…`; only the `ingestor` account (password from configuration, compared in constant time) may write; nobody may use other topics; the name `ingestor` never logs in with a token.
- **Sending spots**: only tokens of the HamQSO project of signed-in users (`TokenUser.IsReader` and `IsAnonymous` false); the login is always the profile's callsign, never one from the request.
- **Tokens** (`SupabaseJwtValidator`): ES256 signature checked with the public keys (JWKS) of the project that issued the token, issuer `https://<project>.supabase.co/auth/v1`, audience `authenticated`, expiry. Accepted projects: HamQSO (`Supabase:Url`) and the readers (`Supabase:ReaderUrls`, today HamQRG `dhmzkhipxvxtbbchvquc`), which may only read like HamQSO users; the alerts stay on HamQSO. A token of any other issuer is refused before any request, so keys are fetched only from the configured projects. Keys cached 10 minutes per project; an unknown key id forces a refresh at most once a minute per project; if Supabase does not answer, the cached keys are kept (tokens signed with them are still accepted, others are refused).
- **CORS**: the HTTP API answers browsers of the origins in `Cors:Origins` only (see [protocol.md](protocol.md#cors)); no cookies are used.
- **Ports**: `8080` is public (Traefik routes `/` to it: `/health`, `/v1/spots`, `/v1/dx/spots`, `/v1/proxy/*`, `/v1/rbn/*`, `/v1/psk/*`); `8081` only in the Docker network (`/mqtt/*` for Mosquitto). The `/mqtt` endpoints check the local port of the connection, not the `Host` header.
- `/health` is public and shows only the state of each entry, never error messages (those go to the log).

## Health

`GET /health` → `{"status": "Healthy|Degraded|Unhealthy", "sources": {"<name>": "ok|failing|starting", …}}`. Entries: every source, `broker` (publishing to Mosquitto), `alerts` (calls to `alert_spots`), `archive` (saves to Postgres), `stations` (F257, only with `Stations:Enabled`: ok when LoTW imported in the last 9 days, eQSL AG in the last 3 and PSKReporter in the last 30 minutes; failing for a few minutes after the first deploy, until the first downloads). Degraded when some entry is failing, Unhealthy when all are. An entry is failing when its last report was a failure. The HTTP status is 200 also when Degraded: monitors must look at the body ([operations.md](operations.md)).

## Decisions

| Decision | Why |
|---|---|
| Own server and broker on Coolify, not Supabase Realtime | No cost per message and no 500-connection cap; the ingestor runs anyway |
| News over MQTT + starting list over REST, no retained lists | The first version retained whole lists per topic: a POTA update (~34 KB) to 500 clients was 17 MB and delivery reached 17 s. With news only, 500 clients get them within 0.9 s |
| No remove, no expiry; the client shows the age | As Ham2K PoLo: the spot time is enough, the server knows nothing about "active" |
| xOTA: one row per activation and band | The REST list of 200 covers all the running activations instead of the last few minutes of respots |
| `seq` from Postgres | One order for MQTT and REST; `since_seq` after a disconnection is a plain query |
| No compression | Decided for simplicity |
| Alerts stay in Supabase (`alert_spots`) | Matching, pushes, US states and statistics in one place for the cron, the server and the self-spots |
| .NET 11 | Chosen to try .NET; RC "go-live" in October 2026, final in November 2026 |
| Web spots through the server, with the profile's callsign | F58 decisions 5 and 13: a browser has no telnet; nobody spots with someone else's callsign; few spots per user; every send logged |
| A pass-through proxy for services without CORS, nothing logged | F58 decision 16: everything of the app works on the web; the user's credentials of other services only pass through |
| RBN for the web over SSE, one shared telnet | F58 decision 9: the coverage test on the web; SSE is plain HTTP (EventSource, CORS, Traefik) and one connection serves everyone, instead of one per user |
| RBN always open, the phone through the server too, skimmer positions and "listening" here | F71 decision 19 and plan: one RBN connection for all of HamQSO; the rules of where a skimmer is and whether it listens live in one place, next to the data |
