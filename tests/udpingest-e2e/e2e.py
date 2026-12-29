#!/usr/bin/env python3
"""F261 E2E: the HamQso.UdpIngest image (deploy/udpingest/compose.yaml) on the host network, a local Supabase with
the F261 migration, and real UDP packets of every program. Example callsigns only. Prints a table of the cases.

Run where `supabase start` runs (Linux, Docker), from the repo root, with SUPABASE_SECRET_KEY of the local project:
    python3 tests/udpingest-e2e/e2e.py
Never on a machine where WSJT-X listens (it sends to 2237: this script never uses it).
"""
import json
import os
import random
import socket
import struct
import subprocess
import sys
import time
import urllib.request

DB = os.environ.get("E2E_DB_CONTAINER", "supabase_db_ham_qso_supabase")
KONG = os.environ.get("E2E_KONG_CONTAINER", "supabase_kong_ham_qso_supabase")
COMPOSE = ["docker", "compose", "-p", "f261e2e", "-f", "deploy/udpingest/compose.yaml", "-f", "tests/udpingest-e2e/compose.e2e.yaml"]
HEALTH = "http://127.0.0.1:18261/health"
A, B, C, D = (f"00000000-0000-0000-0000-000000e2e{x}01" for x in "abcd")
RESULTS = []


# ---------------------------------------------------------------- helpers
def sh(cmd, check=True, **kw):
    r = subprocess.run(cmd, capture_output=True, text=True, **kw)
    if check and r.returncode != 0:
        raise RuntimeError(f"{cmd}: {r.stdout}\n{r.stderr}")
    return r.stdout.strip()


def sql(q):
    return sh(["docker", "exec", "-i", DB, "psql", "-U", "postgres", "-tAX", "-v", "ON_ERROR_STOP=1", "-c", q])


def health():
    try:
        with urllib.request.urlopen(HEALTH, timeout=2) as r:
            return json.load(r)
    except Exception:  # noqa: BLE001
        return None


def wait(cond, timeout=30, step=0.25):
    end = time.time() + timeout
    while time.time() < end:
        v = cond()
        if v:
            return v
        time.sleep(step)
    return cond()


def case(name, ok, evidence):
    RESULTS.append((name, "OK" if ok else "FAIL", evidence))
    print(("OK   " if ok else "FAIL ") + name + " | " + evidence, flush=True)


SOCKS = []


def send(port, data, src="127.0.0.1"):
    """One datagram from src (any 127.x address), on a connected socket kept open: an answer or an ICMP error
    would show up on it (see no_reply)."""
    s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    s.bind((src, 0))
    s.connect(("127.0.0.1", port))
    s.send(data if isinstance(data, bytes) else data.encode())
    SOCKS.append(s)
    return s


def no_reply():
    """Every socket used so far got nothing back: no datagram and no ICMP port unreachable."""
    replies = 0
    for s in SOCKS:
        s.settimeout(0.05)
        try:
            s.recv(65535)
            replies += 1
        except socket.timeout:
            pass
        except OSError:  # ConnectionRefused: ICMP
            replies += 1
        s.close()
    n = len(SOCKS)
    SOCKS.clear()
    return replies, n


# ---------------------------------------------------------------- packets
def wsjtx(type_, id_, *fields, schema=3):
    b = struct.pack(">III", 0xADBCCBDA, schema, type_)
    for f in (id_,) + fields:
        if f is None:
            b += struct.pack(">I", 0xFFFFFFFF)
        else:
            e = f.encode()
            b += struct.pack(">I", len(e)) + e
    return b


def adif(call, station, *, mode="FT8", submode=None, date="20261209", time_on="101530", band="20m",
         freq="14.075123", program="WSJT-X", extra=None):
    def f(n, v):
        return f"<{n}:{len(v.encode())}>{v} "
    s = (f"\n<adif_ver:5>3.1.0\n<programid:{len(program)}>{program}\n<EOH>\n" + f("call", call) + f("gridsquare", "FN42")
         + f("mode", mode) + (f("submode", submode) if submode else "") + f("rst_sent", "-08") + f("rst_rcvd", "-12")
         + f("qso_date", date) + f("time_on", time_on) + f("qso_date_off", date) + f("time_off", "101615")
         + f("band", band) + f("freq", freq) + f("station_callsign", station) + f("my_gridsquare", "JN55")
         + f("tx_pwr", "50"))
    for k, v in (extra or {}).items():
        s += f(k, v)
    return s + "<EOR>"


def logged(call, station, id_="WSJT-X", **kw):
    return wsjtx(12, id_, adif(call, station, program=id_.split(" ")[0], **kw))


# Real WSJT-X 2.2.2 captures (wsjtx-go tests, Apache 2.0): heartbeat, status, Logged ADIF of T3ST by N0CLL.
REAL_HEARTBEAT = bytes.fromhex("adbccbda00000002000000000000000657534a542d580000000300000005322e322e3200000006306439623936")
REAL_STATUS = bytes.fromhex(
    "adbccbda00000002000000010000000657534a542d5800000000006bf0d000000003465438ffffffff000000032d313500000003465438"
    "000000000003730000079e000000054e30434c4c00000006444d37394c56ffffffff00ffffffff0000ffffffffffffffff0000000744656661756c7400000000")
REAL_LOGGED_ADIF = bytes.fromhex(
    "adbccbda000000020000000c0000000657534a542d580000015c0a3c616469665f7665723a353e332e312e300a3c70726f6772616d69643a"
    "363e57534a542d580a3c454f483e0a3c63616c6c3a343e54335354203c677269647371756172653a343e4a4b3733203c6d6f64653a333e46"
    "5438203c7273745f73656e743a323e2d38203c7273745f726376643a323e2d39203c71736f5f646174653a383e3230323031303330203c74"
    "696d655f6f6e3a363e313230383136203c71736f5f646174655f6f66663a383e3230323031303330203c74696d655f6f66663a363e313230"
    "393136203c62616e643a333e34306d203c667265713a383e372e303735393530203c73746174696f6e5f63616c6c7369676e3a353e4e3043"
    "4c4c203c6d795f677269647371756172653a363e444d37394c56203c74785f7077723a313e35203c636f6d6d656e743a373e436f6d6d656e"
    "74203c6e616d653a343e4a657373203c6f70657261746f723a353e5433535452203c454f523e")


def n1mm(call, mycall, is_original="True", ts="2026-12-09 16:43:38", txfreq="1402512", root="contactinfo"):
    return f"""<?xml version="1.0" encoding="utf-8"?>
<{root}><app>N1MM</app><contestname>CQWWCW</contestname><contestnr>73</contestnr><timestamp>{ts}</timestamp>
<mycall>{mycall}</mycall><band>14</band><rxfreq>{txfreq}</rxfreq><txfreq>{txfreq}</txfreq><operator>{mycall}</operator>
<mode>CW</mode><call>{call}</call><snt>599</snt><sntnr>5</sntnr><rcv>599</rcv><rcvnr>0</rcvnr><exchange1>5</exchange1>
<power>100</power><IsOriginal>{is_original}</IsOriginal><StationName>CONTEST-PC</StationName>
<ID>f9ffac4fcd3e479ca86e137df1338531</ID></{root}>"""


N1MM_RADIOINFO = """<?xml version="1.0" encoding="utf-8"?>
<RadioInfo><app>N1MM</app><StationName>CONTEST-PC</StationName><RadioNr>1</RadioNr><Freq>1402100</Freq>
<TXFreq>1402100</TXFreq><Mode>CW</Mode><OpCall>IU0AAA</OpCall><IsRunning>False</IsRunning></RadioInfo>"""


def plain_adif(call, station, program="GridTracker", time_on="203015"):
    return (f"<call:{len(call)}>{call} <gridsquare:4>FN42 <mode:3>FT4 <rst_sent:3>-10 <rst_rcvd:3>-05 <qso_date:8>20261209 "
            f"<time_on:6>{time_on} <band:3>20m <freq:9>14.080500 <station_callsign:{len(station)}>{station} "
            f"<programid:{len(program)}>{program} <eor>")


def js8_log(call, station):
    a = (f"<call:{len(call)}>{call} <mode:4>MFSK <submode:3>JS8 <qso_date:8>20261209 <time_on:6>211500 <band:3>40m "
         f"<freq:8>7.079000 <station_callsign:{len(station)}>{station} <eor>")
    return json.dumps({"params": {"_ID": -1}, "type": "LOG.QSO", "value": a})


JS8_ACTIVITY = json.dumps({"params": {"DIAL": 7078000, "FREQ": 7079500, "SNR": -12}, "type": "RX.ACTIVITY",
                           "value": "K1ABC: IU0AAA SNR -12"})


# ---------------------------------------------------------------- data
def seed():
    sql(f"""
    delete from public.qsos where user_id in ('{A}','{B}','{C}','{D}');
    delete from auth.users where id in ('{A}','{B}','{C}','{D}');
    insert into auth.users (id, instance_id, aud, role, email, is_anonymous, raw_app_meta_data, raw_user_meta_data, created_at, updated_at)
    select x.id::uuid, '00000000-0000-0000-0000-000000000000', 'authenticated', 'authenticated', x.mail, false, '{{}}', '{{}}', now(), now()
      from (values ('{A}', 'e2e-a@example.com'), ('{B}', 'e2e-b@example.com'), ('{C}', 'e2e-c@example.com'), ('{D}', 'e2e-d@example.com')) x(id, mail);
    update public.profiles set callsign = 'IU0AAA' where id = '{A}';
    update public.profiles set callsign = 'IU0BBB' where id = '{B}';
    update public.profiles set callsign = 'IU0CCC' where id = '{C}';
    update public.profiles set callsign = 'IU0DDD' where id = '{D}';
    insert into public.station_profiles (id, user_id, client_modified_at, name, station_callsign, locator, is_default) values
      ('e2e00000-0000-0000-0000-0000000000a1', '{A}', now(), 'Casa', 'IU0AAA', 'JN55AA', true),
      ('e2e00000-0000-0000-0000-0000000000a2', '{A}', now(), 'Club', 'IQ0XXX', 'JN55BB', false),
      ('e2e00000-0000-0000-0000-0000000000b1', '{B}', now(), 'Casa', 'IU0BBB', null, true),
      ('e2e00000-0000-0000-0000-0000000000c1', '{C}', now(), 'Casa', 'IU0CCC', null, true),
      ('e2e00000-0000-0000-0000-0000000000d1', '{D}', now(), 'Casa', 'IU0DDD', null, true);
    insert into public.operations (id, user_id, client_modified_at, type, station_profile_id, station_callsign, started_at) values
      ('e2e00000-0000-0000-0000-00000000a0e1', '{A}', now(), 'home', 'e2e00000-0000-0000-0000-0000000000a1', 'IU0AAA', now() - interval '1 year'),
      ('e2e00000-0000-0000-0000-00000000a0c1', '{A}', now(), 'home', 'e2e00000-0000-0000-0000-0000000000a2', 'IQ0XXX', now() - interval '1 year'),
      ('e2e00000-0000-0000-0000-00000000b0e1', '{B}', now(), 'home', 'e2e00000-0000-0000-0000-0000000000b1', 'IU0BBB', now() - interval '1 year'),
      ('e2e00000-0000-0000-0000-00000000c0e1', '{C}', now(), 'home', 'e2e00000-0000-0000-0000-0000000000c1', 'IU0CCC', now() - interval '1 year'),
      ('e2e00000-0000-0000-0000-00000000d0e1', '{D}', now(), 'home', 'e2e00000-0000-0000-0000-0000000000d1', 'IU0DDD', now() - interval '1 year');
    """)
    return {u: int(sql(f"select private.log_port_enable('{u}')")) for u in (A, B, C, D)}


def qsos(user, where="true"):
    return int(sql(f"select count(*) from public.qsos where user_id = '{user}' and deleted_at is null and ({where})"))


def k4():
    return qsos(A, "callsign = 'K4AAA'")


def k11():
    return qsos(A, "callsign like 'K11A%'")


def all_qsos():
    return int(sql("select count(*) from public.qsos"))


def row(q):
    return sql(q).split("|")


def daily(col, program=None):
    w = f"and program = '{program}'" if program else ""
    return int(sql(f"select coalesce(sum({col}), 0) from private.log_ingest_daily where day = (now() at time zone 'utc')::date {w}") or 0)


def stat(key):
    h = health()
    return h["packets"][key] if h else -1


def fresh_minute():
    """The limits count per clock minute: start a burst early in a minute, so it does not straddle two."""
    if time.time() % 60 > 40:
        time.sleep(61 - time.time() % 60)


def compose(*args, check=True):
    return sh(COMPOSE + list(args), check=check)


def start_service():
    compose("up", "-d", "--build")
    return wait(lambda: (h := health()) and h["udp_ports_open"] >= 10000 and h["ports_loaded"] and h, 180)


# ---------------------------------------------------------------- cases
def main():
    if not os.environ.get("SUPABASE_SECRET_KEY"):
        sys.exit("SUPABASE_SECRET_KEY is required")
    ports = seed()
    pa, pb, pc, pd = ports[A], ports[B], ports[C], ports[D]
    nobody = next(p for p in range(20000, 30000) if p not in ports.values()
                  and not sql(f"select 1 from private.log_ports where port = {p} union select 1 from private.log_ports_retired where port = {p}"))
    print(f"ports A={pa} B={pb} C={pc} D={pd} nobody={nobody}", flush=True)

    t0 = time.time()
    h = start_service()
    case("Start: image of deploy/udpingest/compose.yaml, host network", bool(h),
         f"{h and h['udp_ports_open']} UDP ports open in {time.time() - t0:.0f}s, active_ports={h and h['active_ports']}")
    mem = sh(["docker", "stats", "--no-stream", "--format", "{{.MemUsage}}", "f261e2e-udpingest-1"], check=False)
    case("Memory with 10,000 sockets", True, f"docker stats: {mem}")

    # 1. every program, to the station log of A (own client address each, at most 5 ports each)
    before = qsos(A)
    send(pa, logged("K1AAA", "IU0AAA", "WSJT-X", time_on="100000"), "127.0.1.1")
    send(pa, logged("K1BBB", "IU0AAA", "JTDX", time_on="100100"), "127.0.1.1")
    send(pa, logged("K1CCC", "IU0AAA", "MSHV", time_on="100200", mode="FT4"), "127.0.1.1")
    send(pa, n1mm("K1DDD", "IU0AAA"), "127.0.1.1")
    send(pa, plain_adif("K1EEE", "IU0AAA"), "127.0.1.1")
    send(pa, plain_adif("K1FFF", "IU0AAA", program="JTAlert", time_on="203515"), "127.0.1.1")
    send(pa, js8_log("K1GGG", "IU0AAA"), "127.0.1.1")
    ok = wait(lambda: qsos(A) - before == 7)
    progs = sql(f"select string_agg(callsign || ':' || (adif_extra ->> 'APP_HAMQSO_PROGRAM') || ':' || mode || coalesce('/' || submode, ''), ' ' order by callsign) "
                f"from public.qsos where user_id = '{A}' and origin = 'program'")
    case("WSJT-X, JTDX, MSHV, N1MM, GridTracker, JTAlert, JS8Call: in the station log of A", bool(ok), progs)
    r = row(f"select callsign, station_callsign, to_char(time_on at time zone 'utc', 'YYYY-MM-DD HH24:MI:SS'), freq_hz, band, rst_sent, rst_rcvd, locator, my_locator, power_w, operation_id "
            f"from public.qsos where user_id = '{A}' and callsign = 'K1AAA'")
    case("WSJT-X fields: call, station, time, frequency, band, reports, locators, power, log",
         [x.upper() for x in r[:10]] == ["K1AAA", "IU0AAA", "2026-12-09 10:00:00", "14075123", "20M", "-08", "-12", "FN42", "JN55", "50"]
         and r[10] == "e2e00000-0000-0000-0000-00000000a0e1", "|".join(r))
    r = row(f"select freq_hz, mode, serial_sent, exchange_rcvd, adif_extra ->> 'CONTEST_ID' from public.qsos where user_id = '{A}' and callsign = 'K1DDD'")
    case("N1MM fields: frequency in tens of Hz, serial, exchange, contest", r == ["14025120", "CW", "5", "5", "CQWWCW"], "|".join(r))

    # 2. what is not a QSO
    before = all_qsos()
    for p in (REAL_HEARTBEAT, REAL_STATUS, wsjtx(2, "WSJT-X", "decode"), wsjtx(5, "WSJT-X", "qso logged"), N1MM_RADIOINFO,
              n1mm("K9ZZZ", "IU0AAA", is_original="False"), n1mm("K9ZZZ", "IU0AAA", root="contactreplace"),
              n1mm("K9ZZZ", "IU0AAA", root="contactdelete"), JS8_ACTIVITY):
        send(pb, p, "127.0.1.2")
    time.sleep(2)
    seen = wait(lambda: sql(f"select last_program from private.log_ports where port = {pb}") or None, 10)
    case("Heartbeat, status, decode, QSO Logged (type 5), RadioInfo, N1MM copy/replace/delete, JS8 activity: nothing logged",
         all_qsos() == before, f"qsos unchanged ({before}); port B last_program={seen} (program connected)")

    # 3. malformed, truncated, huge, random, XXE
    before = all_qsos()
    good = logged("K2AAA", "IU0AAA")
    bad = [b"", b"\x00", good[:4], good[:13], good[:40], good[:-10], b"\xad\xbc\xcb\xda" + os.urandom(200),
           good[:22] + b"\x7f\xff\xff\xff" + good[26:], os.urandom(1500), b"<?xml version='1.0'?><contactinfo><call>K2BBB",
           b"<?xml version='1.0'?><!DOCTYPE c [<!ENTITY x SYSTEM 'file:///etc/passwd'>]><contactinfo><call>&x;</call><mycall>IU0AAA</mycall><timestamp>2026-12-09 10:00:00</timestamp><mode>CW</mode><band>14</band></contactinfo>",
           b"{\"type\":\"LOG.QSO\",\"value\":", b"<call:99>K2CCC <eor>", good + b"\x00" * 20_000, b"x" * 65_000,
           b"GET / HTTP/1.1\r\nHost: udp.hamqso.app\r\n\r\n"]
    for p in bad:
        send(pd, p, "127.0.1.3")
    time.sleep(2)
    h = health()
    case("Malformed, truncated, huge (20 KB, 64 KB), random, XML with DTD (XXE): dropped, server alive",
         all_qsos() == before and h is not None, f"{len(bad)} packets; qsos unchanged; ignored={h and h['packets']['ignored']}")

    # 4. wrong port, someone else's port, foreign callsign
    before_a, before_all = qsos(A), all_qsos()
    send(nobody, logged("K3AAA", "IU0AAA"), "127.0.1.4")
    send(pb, logged("K3BBB", "IU0AAA"), "127.0.1.4")
    send(pa, REAL_LOGGED_ADIF, "127.0.1.4")
    send(pa, logged("K3CCC", "IK0ZZZ"), "127.0.1.4")
    send(pb, logged("K3DDD", "IU0BBB"), "127.0.1.4")
    wait(lambda: qsos(B) == 1)
    time.sleep(1)
    reasons = sql(f"select string_agg(port::text || ':' || coalesce(last_refused_reason, '') || ':' || coalesce(last_refused_detail, ''), ' ') from private.log_ports where port in ({pa}, {pb})")
    case("A port of nobody: nothing written", all_qsos() - before_all == 1 and stat("inactive_port") >= 1,
         f"inactive_port={stat('inactive_port')}")
    case("The port of B with the callsign of A: refused, nothing in the log of A", qsos(A) == before_a and qsos(B, "callsign = 'K3BBB'") == 0,
         f"A {before_a}->{qsos(A)}; {reasons}")
    case("Foreign callsign (the real WSJT-X capture of N0CLL, and IK0ZZZ) on the port of A: refused",
         qsos(A) == before_a and daily("refused_callsign") >= 3, f"refused_callsign today={daily('refused_callsign')}")
    case("The port of B writes in the log of B only", qsos(B, "callsign = 'K3DDD' and operation_id = 'e2e00000-0000-0000-0000-00000000b0e1'") == 1, "K3DDD in the station log of B")

    # 5. duplicates: R7 always, Avvisa saves, Blocca discards
    before = qsos(A)
    send(pa, logged("K4AAA", "IU0AAA", time_on="110000"), "127.0.1.5")
    wait(lambda: qsos(A) == before + 1)
    send(pa, logged("K4AAA", "IU0AAA", time_on="110500"), "127.0.1.5")
    send(pa, logged("K4AAA", "IU0AAA", time_on="113000"), "127.0.1.5")
    wait(lambda: qsos(A) == before + 2)
    time.sleep(1.5)
    case("Same QSO twice (±10 min): saved once (duplicate)", qsos(A, "callsign = 'K4AAA'") == 2 and daily("duplicate") >= 1,
         f"K4AAA rows={k4()}, duplicate today={daily('duplicate')}")
    case("Without Blocca (Avvisa, the station log default) the same call 30 min later is saved", qsos(A, "callsign = 'K4AAA'") == 2, "11:00 and 11:30 saved")
    sql("update public.operations set dupe_action = 'block', client_modified_at = now() where id = 'e2e00000-0000-0000-0000-00000000a0e1'")
    send(pa, logged("K4AAA", "IU0AAA", time_on="150000"), "127.0.1.5")
    send(pa, logged("K4AAA", "IU0AAA", time_on="150000", band="40m", freq="7.074000"), "127.0.1.5")
    wait(lambda: qsos(A, "callsign = 'K4AAA'") == 3)
    time.sleep(1.5)
    case("With Blocca the same call, band and mode the same day is discarded; another band is saved",
         qsos(A, "callsign = 'K4AAA'") == 3 and daily("refused_dupe_blocked") >= 1,
         f"K4AAA rows={k4()}, refused_dupe_blocked={daily('refused_dupe_blocked')}")
    sql("update public.operations set dupe_action = null, client_modified_at = now() where id = 'e2e00000-0000-0000-0000-00000000a0e1'")

    # 6. open activity and station log of a station profile
    sql(f"""insert into public.operations (id, user_id, client_modified_at, type, station_profile_id, station_callsign, started_at, refs, dupe_rule)
            values ('e2e00000-0000-0000-0000-00000000a0a1', '{A}', now(), 'xota', 'e2e00000-0000-0000-0000-0000000000a1', 'IU0AAA/P',
                    now() - interval '1 hour', '[{{"program":"POTA","ref":"IT-0001"}}]', 'perBandMode')""")
    send(pa, logged("K5AAA", "IU0AAA/P"), "127.0.1.6")
    send(pa, n1mm("K5BBB", "IQ0XXX"), "127.0.1.6")
    wait(lambda: qsos(A, "callsign in ('K5AAA', 'K5BBB')") == 2)
    r = sql(f"select string_agg(callsign || '->' || operation_id || coalesce(' ' || my_refs::text, ''), ', ' order by callsign) from public.qsos where callsign in ('K5AAA', 'K5BBB')")
    case("Open activity: the QSO goes there with its references",
         qsos(A, "callsign = 'K5AAA' and operation_id = 'e2e00000-0000-0000-0000-00000000a0a1'") == 1, r)
    case("Callsign of a station profile (club IQ0XXX): its station log",
         qsos(A, "callsign = 'K5BBB' and operation_id = 'e2e00000-0000-0000-0000-00000000a0c1'") == 1, r)
    sql("update public.operations set ended_at = now(), client_modified_at = now() where id = 'e2e00000-0000-0000-0000-00000000a0a1'")

    # 7. flood and limits
    fresh_minute()
    send(pc, REAL_HEARTBEAT, "127.0.2.2")  # the program of C is already sending: its source is trusted on the port
    time.sleep(0.5)
    for _ in range(700):
        send(pc, b"x", "127.0.2.1")
        time.sleep(0.002)  # paced: a burst would overflow the socket buffer and the kernel would drop part of it
    time.sleep(1)
    send(pc, logged("K6AAA", "IU0CCC"), "127.0.2.1")
    send(pc, logged("K6BBB", "IU0CCC"), "127.0.2.2")
    K6A = "callsign = 'K6AAA'"
    wait(lambda: qsos(C, "callsign = 'K6BBB'") == 1, 10)
    time.sleep(1)
    case("Flood of a port (700 junk packets in a minute): past 600 dropped unread, even a QSO from the flooding source",
         stat("port_flood") >= 100 and qsos(C, K6A) == 0, f"port_flood={stat('port_flood')}, K6AAA rows={qsos(C, K6A)}")
    case("During the flood the program already sending (trusted source) still logs", qsos(C, "callsign = 'K6BBB'") == 1, "K6BBB saved")
    before_lim = stat("qso_limit")
    fresh_minute()
    for i in range(40):
        send(pd, logged(f"K7A{i:02d}", "IU0DDD", time_on=f"12{i:02d}00"), "127.0.2.3")
    wait(lambda: qsos(D) >= 30, 20)
    time.sleep(4)
    case("40 QSO in a minute on a port: 30 saved, 10 refused (limit) and counted",
         qsos(D) == 30 and stat("qso_limit") - before_lim == 10 and daily("refused_limit") >= 10,
         f"saved={qsos(D)}, qso_limit={stat('qso_limit') - before_lim}, refused_limit today={daily('refused_limit')}")
    scan = "127.0.2.4"
    blocked0 = stat("address_blocked")
    for p in range(29000, 29006):
        send(p, b"x", scan)
    # Each port has its own receive loop: wait for the block before the QSO, or it may be read first.
    wait(lambda: stat("address_blocked") > blocked0, 10)
    send(pa, logged("K8AAA", "IU0AAA"), scan)
    time.sleep(2)
    case("An address scanning more than 5 ports is ignored on every port", qsos(A, "callsign = 'K8AAA'") == 0 and stat("address_blocked") >= blocked0 + 2,
         f"address_blocked={stat('address_blocked')}")
    g0 = stat("global_limit")
    blast = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    blast.bind(("127.0.2.5", 0))
    t = time.time()
    for _ in range(30000):
        blast.sendto(b"\x00", ("127.0.0.1", 29500))
    dt = time.time() - t
    blast.close()
    time.sleep(1)
    case("Global limit (5000 packets a second)", stat("global_limit") > g0, f"30000 packets in {dt:.2f}s, global_limit={stat('global_limit') - g0}")
    send(pa, logged("K8BBB", "IU0AAA"), "127.0.2.6")
    case("After the flood the server still logs", bool(wait(lambda: qsos(A, "callsign = 'K8BBB'") == 1)), "K8BBB saved")

    # 7b. numbers out of range, many refusals on a port
    send(pa, wsjtx(12, "WSJT-X", adif("K7ZZZ", "IU0AAA", time_on="235900", extra={"dxcc": "99999999999", "srx": "12345678901", "cqz": "5"})), "127.0.2.6")
    wait(lambda: qsos(A, "callsign = 'K7ZZZ'") == 1, 10)
    r = row("select coalesce(dxcc::text, 'null'), coalesce(serial_rcvd::text, 'null'), coalesce(cq_zone::text, 'null') from public.qsos where callsign = 'K7ZZZ'")
    case("A QSO with numbers out of range (dxcc 99999999999, srx 12345678901): saved, those fields empty", r == ["null", "null", "5"], "|".join(r))
    refused0 = int(sql(f"select refused_today from private.log_ports where port = {pb}") or 0)
    for i in range(25):
        send(pb, plain_adif(f"K0R{i:02d}", "IK0ZZZ", time_on=f"21{i:02d}00"), "127.0.2.8")
        time.sleep(0.1)
    wait(lambda: int(sql(f"select refused_today from private.log_ports where port = {pb}") or 0) >= refused0 + 25, 20)
    alerts = sql("select count(*) from public.error_events e join public.error_issues i on i.id = e.issue_id "
                 "where i.fingerprint = encode(sha256('log_port_refused_many'::bytea), 'hex')")
    detail = sql("select e.context::text from public.error_events e join public.error_issues i on i.id = e.issue_id "
                 "where i.fingerprint = encode(sha256('log_port_refused_many'::bytea), 'hex') limit 1")
    case("Many refused QSO on one port (spray with a wrong callsign): one alert log_port_refused_many in error_events",
         alerts == "1" and f'"port": {pb}' in (detail or ""),
         f"refused today {refused0}->{sql(f'select refused_today from private.log_ports where port = {pb}')}, alerts={alerts}, context={detail}")

    # 8. Cambia porta
    new = int(sql(f"select private.log_port_regenerate('{A}')"))
    time.sleep(4)
    send(pa, logged("K9AAA", "IU0AAA"), "127.0.3.1")
    send(new, logged("K9BBB", "IU0AAA"), "127.0.3.1")
    wait(lambda: qsos(A, "callsign = 'K9BBB'") == 1)
    time.sleep(1)
    case("Cambia porta: the old port writes nothing, the new one works at once (no restart)",
         qsos(A, "callsign = 'K9AAA'") == 0 and qsos(A, "callsign = 'K9BBB'") == 1, f"old {pa} -> new {new}")
    pa = new

    # 9. restart
    compose("restart", "udpingest")
    h = wait(lambda: (h := health()) and h["udp_ports_open"] >= 10000 and h["ports_loaded"] and h, 120)
    send(pa, logged("K10AA", "IU0AAA"), "127.0.3.2")
    case("Restart of the service: back listening, logging", bool(h) and bool(wait(lambda: qsos(A, "callsign = 'K10AA'") == 1)),
         f"udp_ports_open={h and h['udp_ports_open']}")

    # 10. Supabase unreachable, also across a restart: nothing lost, the error reaches error_events
    sh(["docker", "stop", KONG])
    for i in range(3):
        send(pa, logged(f"K11A{i}", "IU0AAA", time_on=f"13{i:02d}00"), "127.0.3.3")
    time.sleep(5)
    waiting = health()["waiting"]
    compose("restart", "udpingest")
    spool = compose("exec", "-T", "udpingest", "cat", "/data/spool.jsonl", check=False)
    h = wait(lambda: (h := health()) and h["udp_ports_open"] >= 10000 and h, 120)
    waiting_after = h and h["waiting"]
    send(pa, logged("K11A3", "IU0AAA", time_on="130300"), "127.0.3.3")
    time.sleep(2)
    sh(["docker", "start", KONG])
    ok = wait(lambda: qsos(A, "callsign like 'K11A%'") == 4, 90)
    errs = wait(lambda: int(sql("select count(*) from public.error_events e join public.error_issues i on i.id = e.issue_id where e.origin = 'server' and e.function_name = 'log_ingest' and i.fingerprint = encode(sha256('log_ingest_backend_unavailable'::bytea), 'hex')")) or None, 60)
    case("Supabase unreachable: the QSO wait (also across a restart, spool) and land when it is back",
         bool(ok) and waiting == 3, f"waiting={waiting}; after restart waiting={waiting_after}; landed={k11()}/4")
    case("The outage reaches error_events (function log_ingest)", bool(errs), f"error_events BackendUnavailable={errs}")

    # 11. no answer, ever
    replies, n = no_reply()
    case("The server never answers: no datagram and no ICMP on any socket used", replies == 0, f"{replies} replies on {n} sockets")
    probe = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    probe.connect(("127.0.0.1", 30500))
    probe.send(b"x")
    probe.settimeout(0.5)
    try:
        probe.recv(10)
        control = "data"
    except ConnectionRefusedError:
        control = "ICMP port unreachable"
    except socket.timeout:
        control = "nothing"
    case("Control: a port outside the range does answer ICMP (the check above can see it)", control == "ICMP port unreachable", control)
    out = sh(["docker", "exec", "f261e2e-udpingest-1", "cat", "/proc/net/snmp"], check=False)
    udp = [l for l in out.splitlines() if l.startswith("Udp:")]
    case("UDP counters of the network namespace", True, " / ".join(udp))

    logs = compose("logs", "--no-color", "udpingest", check=False)
    print("\n---- service log (tail) ----\n" + "\n".join(logs.splitlines()[-25:]))
    print("\n| # | Case | Outcome | Evidence |\n|---|---|---|---|")
    for i, (n_, o, e) in enumerate(RESULTS, 1):
        print(f"| {i} | {n_} | {o} | {e.replace('|', '/')} |")
    failed = [r for r in RESULTS if r[1] != "OK"]
    print(f"\n{len(RESULTS) - len(failed)}/{len(RESULTS)} OK")
    return 1 if failed else 0


if __name__ == "__main__":
    try:
        code = main()
    finally:
        if os.environ.get("E2E_KEEP") != "1":
            subprocess.run(COMPOSE + ["down", "-v"], capture_output=True)
        subprocess.run(["docker", "start", KONG], capture_output=True)
    sys.exit(code)
