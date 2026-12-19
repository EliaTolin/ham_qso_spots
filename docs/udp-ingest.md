# UDP ingest (F261): QSO from the logging programs

`src/HamQso.UdpIngest` receives the QSO that WSJT-X, JTDX, MSHV, N1MM Logger+, GridTracker, JTAlert and JS8Call send
over UDP, and writes them in the HamQSO log of the owner of the port. Every user with a callsign has a personal port
(20000–29999) on `udp.hamqso.app`; the app shows it, *Cambia porta* gives a new one.

It is a separate service from the spot server: its own image, its own Coolify application, nothing shared at run time.

## What it does

1. **Listens** on every port of the range (10,000 sockets, assigned or not), IPv4 and IPv6. It **never sends**: no
   answer, no ICMP "port unreachable" (a closed port would answer one), nothing towards the programs.
2. **Limits** before reading the content (`Limits/IngestLimits.cs`):
   - 5000 packets a second in all;
   - 600 packets a minute per port (WSJT-X sends a status a second: far below);
   - an address that writes to more than 5 ports in an hour is ignored for 24 h (a scanner; IPv6 by /64);
   - 30 QSO a minute and 20,000 a UTC day per port (B437: 5000 stopped a whole log sent at 30 a minute); a QSO
     refused by the day is reported apart (`refused_daily_limit`), so the app does not say "too many in a minute";
   - a source (address and port) that sent a packet of a logging program to a port is trusted on that port for 24 h:
     never blocked as a scanner there, and counted apart with 6000 packets a minute. A flood of spoofed packets, or
     other users behind the same address (carrier-grade NAT), do not shut a working program out.
3. **Recognizes** the format (`Parsing/PacketDecoder.cs`) and keeps only the logged QSO:
   - WSJT-X binary (magic `0xADBCCBDA`), type 12 *Logged ADIF* (WSJT-X, JTDX, MSHV); every other type is dropped;
   - N1MM `contactinfo` with `IsOriginal=True` (the copies of other stations of a multi, `contactreplace`,
     `contactdelete`, `RadioInfo`, spots are dropped); XML with a DTD is refused (no XXE);
   - plain ADIF (GridTracker, JTAlert, programs that forward ADIF), up to 50 records a packet;
   - JS8Call JSON `LOG.QSO`.
   Anything else, and every packet over 16 KB, is dropped without an answer. The program is stored as one of the
   known names (WSJT-X, JTDX, MSHV, N1MM, GridTracker, JTAlert, JS8Call, Log4OM, …, matched on the start of what the
   packet says) or `Other`, so the daily numbers do not grow with whatever a packet writes.
4. **Sends** each QSO to `public.log_ingest_qso` (Supabase, secret key), which decides everything: the owner of the
   port, the station callsign (the user's or one of their station profiles, otherwise refused), the log (open
   activity, otherwise the station log of that callsign), the duplicates (*Blocca* discards).
   The service never decides who owns a QSO.
5. **Does not lose** QSO when Supabase is unreachable: they wait in memory (up to 10,000, oldest first) and are retried
   every 30 s; a QSO that fails three times in a row goes to the end of the line (never dropped), so it does not hold
   up the others. On stop the listener stops first, then what waits is written to `SpoolPath` and read back at start
   (an unreadable line is skipped and reported, the others are loaded).
6. **Reports** its errors to `error_events` (`public.error_ingest_server`, origin `server`, function `log_ingest`) and,
   once a minute, the ports seen and the refused (by the minute or by the day) or dropped QSO
   (`public.log_ports_seen` → `private.log_ports`, `private.log_ingest_daily`). No external SDK, no IP address stored.
7. **Samples** (F314, remote diagnostics) a packet it does not recognize, only on a port whose owner has the diagnostics
   on (`diagnostics` of `public.log_ports_active`, read with the ports): the first 200 characters (control characters
   as `.`), the reason and the size go once, in the background, to the edge function `log_ingest_diagnostic`
   (`Ingest/SampleSender.cs`), which cleans the line as every diagnostic line and stores it with
   `public.log_ingest_diagnostic` in the log of the owner of the port, only while its diagnostics is on (checked again
   there). At most 10 a minute per port; a sample that fails is lost. Diagnostics off: nothing leaves the service.

## Deploy

| | |
|---|---|
| Coolify | project **HamQSO**, application **HamQSO_UDPIngest**, Docker Compose from `deploy/udpingest/compose.yaml` |
| Image | `src/HamQso.UdpIngest/Dockerfile` (context: the repo root) |
| Network | `network_mode: host`: 10,000 UDP ports cannot be published one by one, and the host network keeps the client address for the limits |
| Ports | UDP **20000–29999** open in the firewall of the VPS and in the Oracle Cloud security list (ingress UDP, any source); TCP `18261` (health) only on `127.0.0.1` and `10.0.1.1`, dropped from the internet by the host firewall (see below) |
| DNS | `udp.hamqso.app` A/AAAA to the VPS, **not proxied** (UDP) |
| Domain | Coolify, service `udpingest`: `https://udp.hamqso.app:18261` (the `:18261` is the port Traefik calls). Only `https://udp.hamqso.app/health` answers, every other path 404 |
| Files | `ulimits.nofile` 16384 (10,000 sockets + HTTP); volume `udpingest-spool` on `/data` |
| Secrets | `SUPABASE_SECRET_KEY` (the secret key of the project); `UPTIME_KUMA_PUSH_URL` stays empty (the monitor reads `/health`) |
| Database | migrations `20270101000100_f261_udp_ingest.sql` and `20270101009200_f314_udp_sample.sql` and the edge function `log_ingest_diagnostic` of `ham_qso_supabase`, before the service |

Before the first deploy, check that nothing on the host uses the range or the health port:
`ss -Hlnu | awk '{print $4}' | grep -E ':(2[0-9]{4})$'` and `ss -Hlnt | grep ':18261 '` (empty).

### /health through Coolify

The container is on the host network, so Traefik (`coolify-proxy`, on Docker networks) reaches it at
`host.docker.internal`, which inside the proxy is `10.0.1.1` (`docker0`). The service listens for `/health` on
`127.0.0.1` (the Docker healthcheck) and on `10.0.1.1` (`Ingest__HealthAddresses` in the compose), never on every
interface. The host firewall also drops TCP 18261 from the internet (`/etc/iptables/rules.v4`, see
[operations.md](operations.md#host-firewall-udp-ingest)), so the only way in is Traefik, with TLS, and only `/health`.
If `docker0` ever gets another address (Docker `default-address-pools`), set `UDPINGEST_HEALTH_ADDRESSES` in Coolify
to `127.0.0.1,<new address>`: until then the log says `/health not on …` and `https://udp.hamqso.app/health` answers
502 (the UDP ports keep working).

## Configuration

`appsettings.json` holds the defaults; environment variables override them (`Ingest__PortPacketsPerMinute=900`).

| Key | Default | |
|---|---|---|
| `Supabase:Url` | production project | |
| `Supabase:SecretKey` | — | required, from `SUPABASE_SECRET_KEY` |
| `Ingest:FirstPort`, `LastPort` | 20000, 29999 | must match `private.log_port_first/last()` |
| `Ingest:BindAddress` | `::` | dual stack |
| `Ingest:GlobalPacketsPerSecond` | 5000 | |
| `Ingest:PortPacketsPerMinute` | 600 | |
| `Ingest:PortQsosPerMinute`, `PortQsosPerDay` | 30, 20000 | |
| `Ingest:AddressMaxPorts`, `AddressBlock` | 5, 24 h | |
| `Ingest:MaxPending` | 10,000 | QSO waiting for Supabase |
| `Ingest:RetryInterval`, `PortsRefresh`, `SeenFlush` | 30 s, 30 s, 1 min | |
| `Ingest:SpoolPath` | `/data/spool.jsonl` in the image | empty: QSO waiting at stop are lost and reported |
| `Ingest:PushUrl` | empty | Uptime Kuma push (not used: the monitor reads `/health`) |
| `Ingest:HealthPort` | 18261 | |
| `Ingest:HealthAddresses` | empty (compose: `127.0.0.1,10.0.1.1`) | where `/health` listens besides `127.0.0.1`; never `0.0.0.0` or `::`; an address the host does not have is skipped with a warning (the UDP ports start anyway) |

## Monitoring

- `GET https://udp.hamqso.app/health` (or `http://127.0.0.1:18261/health` on the host): ports open, active ports,
  `backend` (`ok` while Supabase answered in the last two minutes, else `failing`), QSO waiting, errors waiting, stray alerts and diagnostic samples waiting, the packet
  counters (`received`, `global_limit`, `address_blocked`, `port_flood`, `inactive_port`, `ignored`, `known`, `qsos`,
  `qso_limit`, `dropped`), the results of Supabase and `backend_ok_at`. 503 when no port listens (the Docker
  healthcheck); fewer ports than the range are reported as `log_ingest_bind_failed`.
- Uptime Kuma (Aurora): monitor **HamQSO_UDPIngest**, type **HTTP(s) - Keyword** on `https://udp.hamqso.app/health`,
  keyword `"backend":"ok"`, 60 s, 2 retries, notification AuroraStatus, certificate expiry on. Down: the service is down
  or has no port open (503), Supabase has not answered for two minutes, or the proxy route is gone. The push
  (`PushUrl`) is still in the code, unused.
- Errors: the backoffice, issues of origin `server`, function `log_ingest` (`log_ingest_backend_unavailable`,
  `log_ingest_qso_rejected`, `log_ingest_outbox_full`, `log_ingest_lost_on_stop`, `log_ingest_bind_failed`, …), and
  `log_ports_low` when fewer than 1000 ports are free.
- Daily numbers per program: `private.log_ingest_daily`.
- `log_port_refused_many` (from the database, not the service): a port with 20 refused QSO in a UTC day. See below.

## Known risk

UDP has no login: whoever knows a user's port and callsign can send QSO that end up in that user's log (the port is
one of 10,000, but a scanner can spray all of them with a common callsign: the address limit slows it, spoofed
addresses get around it). Only a callsign of the port's owner or of their station profiles is logged, so a random
spray is mostly refused, and many refusals on one port raise `log_port_refused_many`, which tells someone is trying.
The user can change port (*Cambia porta*) or turn it off. Binding a port to the addresses that use it is a separate
task.

## Tests

- Unit: `dotnet test --project tests/HamQso.UdpIngest.Tests` (real packets of every program, limits, outage, spool,
  real loopback sockets: no answer, no ICMP).
- End to end: `tests/udpingest-e2e/e2e.py`, on a Linux machine with a local Supabase (`supabase start` in
  `ham_qso_supabase`) and Docker: it builds the image with `deploy/udpingest/compose.yaml`, seeds four example users
  and sends real UDP packets of every program. Never on a machine where a WSJT-X listens on 2237.
