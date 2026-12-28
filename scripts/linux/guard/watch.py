#!/usr/bin/python3 -I
"""Looks once a minute whether something about this server's security changed, and writes it down for JARVIS, who tells the owner's phone.

It only reads: the journal (sign-ins, sudo, the firewall's refusals), accounts, the files that decide who gets in and what starts, listening ports, the firewall,
Tailscale Funnel. No passwords, keys or file contents are kept or written: changes are seen by a hash. State: /var/lib/jarvis-guard. Installed by harden.sh.
"""
import glob, hashlib, json, os, pwd, re, subprocess, sys, time

HOME = os.environ.get("STATE_DIRECTORY", "/var/lib/jarvis-guard")
STATE, EVENTS, CURSOR = (os.path.join(HOME, f) for f in ("state.json", "events.jsonl", "cursor"))
FILES = ["/etc/ssh/sshd_config", "/etc/ssh/sshd_config.d/*", "/etc/sudoers", "/etc/sudoers.d/*", "/etc/sudoers-rs", "/root/.ssh/authorized_keys", "/home/*/.ssh/authorized_keys", "/etc/ld.so.preload", "/etc/pam.d/*"]
STARTS = ["/etc/systemd/system/*.service", "/etc/systemd/system/*.timer", "/etc/cron.d/*", "/etc/crontab", "/var/spool/cron/crontabs/*", "/etc/ufw/*.rules", "/opt/n8n/compose.yml", "/opt/n8n/guard.nft", "/usr/local/bin/*", "/usr/local/lib/jarvis-*/*"]
events, now = [], time.time()


def run(*args):
    try:
        return subprocess.run(args, capture_output=True, text=True, timeout=20, env={"PATH": "/usr/sbin:/usr/bin:/sbin:/bin", "LC_ALL": "C"}).stdout
    except (OSError, subprocess.TimeoutExpired):
        return None


def tell(subject, level, what):
    events.append({"n": int(now * 1000) + len(events), "at": time.strftime("%Y-%m-%dT%H:%M:%S"), "subject": subject, "level": level, "what": what})


def hashes(patterns):
    found = {}
    for path in sorted(p for pattern in patterns for p in glob.glob(pattern)):
        try:
            with open(path, "rb") as f:
                found[path] = hashlib.file_digest(f, "sha256").hexdigest()[:32]
        except OSError:
            pass
    return found


def accounts():
    people = sorted(p.pw_name for p in pwd.getpwall() if p.pw_uid == 0 or not p.pw_shell.endswith(("nologin", "false", "sync")))
    rights = {}
    with open("/etc/group") as f:
        for line in f:
            name, _, _, members = line.rstrip("\n").split(":")
            if name in ("sudo", "docker", "lxd", "adm", "shadow", "disk"):
                rights[name] = sorted(m for m in members.split(",") if m)
    return {"people": people, "rights": rights}


def listening():
    """TCP that other devices could reach. Tailscale's own doors change their port at every start and are left out."""
    out = run("ss", "-H", "-tlnp")
    if out is None:
        return None
    found = set()
    for line in out.splitlines():
        where = line.split()[3]
        host, port = where.rsplit(":", 1)
        program = (re.search(r'\(\("([^"]+)"', line) or [None, "?"])[1]
        if host.startswith(("127.", "[::1]", "[::ffff:127.")) or program == "tailscaled":
            continue
        found.add(f"{port} {program}")
    return sorted(found)


def misplaced():
    """Programs of system accounts that run out of a folder for temporary files. The owner's own aren't looked at: that's how he builds things."""
    found = set()
    for d in glob.glob("/proc/[0-9]*"):
        try:
            uid, exe = os.stat(d).st_uid, os.readlink(d + "/exe")
        except OSError:
            continue
        if not 1000 <= uid < 60000 and exe.startswith(("/tmp/", "/var/tmp/", "/dev/shm/")):
            found.add(f"{exe.split(' ')[0]} ({uid})")
    return sorted(found)


def journal(state):
    first = not os.path.exists(CURSOR)
    args = ["journalctl", "--no-pager", "-o", "json", "--output-fields=MESSAGE,SYSLOG_IDENTIFIER", f"--cursor-file={CURSOR}"]
    if first:
        run(*args, "-n", "1")
        return
    out = run(*args, "-t", "sshd", "-t", "sshd-session", "-t", "sudo", "-t", "su", "-t", "kernel")
    failed, blocked, denied = state.setdefault("failed", []), state.setdefault("blocked", []), state.setdefault("denied", [])
    for line in (out or "").splitlines():
        try:
            entry = json.loads(line)
        except ValueError:
            continue
        text, who = entry.get("MESSAGE"), entry.get("SYSLOG_IDENTIFIER")
        if not isinstance(text, str):
            continue
        if who in ("sshd", "sshd-session"):
            if m := re.match(r"Accepted (\S+) for (\S+) from (\S+)", text):
                how, name, ip = m.groups()
                if how == "password":
                    tell(f"password:{ip}", "critical", f"{name} signed in over SSH with a password, from {ip}")
                elif ip not in state["known"]:
                    tell(f"login:{ip}", "warning", f"{name} signed in over SSH from a new address, {ip}")
                if ip not in state["known"]:
                    state["known"].append(ip)
            elif m := re.match(r"(?:Failed \S+ for .*|Invalid user .*|Connection closed by (?:authenticating|invalid) user .*|Disconnected from (?:authenticating|invalid) user .*) (?:from )?([0-9a-f.:]{3,}) port", text):
                failed.append([now, m[1]])
        elif who in ("sudo", "su") and re.search(r"authentication failure|incorrect password", text, re.I):
            denied.append([now, who])
        elif who == "kernel" and "[UFW BLOCK]" in text and (m := re.search(r"IN=\S+ .*SRC=(\S+) .*DPT=(\d+)", text)):
            blocked.append([now, m[1], m[2]])
    for key in ("failed", "blocked", "denied"):
        state[key] = [x for x in state[key] if now - x[0] < 600][-2000:]
    for ip in {x[1] for x in state["failed"]}:
        if (n := sum(x[1] == ip for x in state["failed"])) >= 6:
            tell(f"guess:{ip}", "warning", f"{n} failed SSH sign-ins from {ip} in ten minutes")
            state["failed"] = [x for x in state["failed"] if x[1] != ip]
    if len(state["denied"]) >= 3:
        tell("sudo", "warning", f"a wrong password was typed for administrator rights {len(state['denied'])} times in ten minutes")
        state["denied"] = []
    for ip in {x[1] for x in state["blocked"]}:
        if len({x[2] for x in state["blocked"] if x[1] == ip}) >= 8:
            tell(f"scan:{ip}", "warning", f"{ip} is trying one port after the other")
            state["blocked"] = [x for x in state["blocked"] if x[1] != ip]


def differs(state, key, value, name, level, limit=4):
    """What was added, changed or removed since the last look."""
    old, state[key] = state.get(key), value
    if old is None:
        return
    for path in [p for p in sorted(set(old) | set(value)) if old.get(p) != value.get(p)][:limit]:
        tell(f"{name}:{path}", level, f"{path} was {'added' if path not in old else 'removed' if path not in value else 'changed'}")


def lasting(state, key, bad, subject, level, what):
    """Told when it has been so twice in a row, once until it's good again."""
    counts = state.setdefault("bad", {})
    n = counts[key] = counts.get(key, 0) + 1 if bad else 0
    if n == 2:
        tell(subject, level, what)


def main():
    try:
        with open(STATE) as f:
            state = json.load(f)
    except (OSError, ValueError):
        state = {}
    if "known" not in state:   # who has signed in with a key before isn't news
        before = run("journalctl", "--no-pager", "-o", "cat", "-t", "sshd-session", "-t", "sshd", "-g", "Accepted publickey") or ""
        state["known"] = sorted(set(re.findall(r" from (\S+) port", before)))
    journal(state)
    differs(state, "files", hashes(FILES), "file", "warning")
    differs(state, "starts", hashes(STARTS), "file", "notice")

    a, old = accounts(), state.get("accounts")
    state["accounts"] = a
    if old:
        for name in sorted(set(a["people"]) - set(old["people"])):
            tell(f"account:{name}", "critical", f"account {name} can sign in now")
        for group, members in a["rights"].items():
            for name in sorted(set(members) - set(old["rights"].get(group, []))):
                tell(f"account:{name}:{group}", "critical" if group in ("sudo", "docker", "lxd", "disk") else "warning", f"{name} is in the group \"{group}\" now")

    if (doors := listening()) is not None:
        seen = state.setdefault("doors", doors)
        for door in [d for d in doors if d not in seen]:
            if door in state.get("doors_maybe", []):
                port, program = door.split(" ", 1)
                tell(f"port:{port}", "warning", f"a new program accepts connections: {program}, port {port}")
                seen.append(door)
        state["doors_maybe"] = [d for d in doors if d not in seen]
    odd = misplaced()
    for x in [x for x in odd if x in state.get("odd_maybe", []) and x not in state.setdefault("odd", [])]:
        tell(f"process:{x}", "critical", f"a system account runs {x.split(' ')[0]}")
        state["odd"].append(x)
    state["odd_maybe"] = odd

    chains = [run(t, "-S", "INPUT") for t in ("iptables", "ip6tables")]
    lasting(state, "firewall", any(c and not ("-P INPUT DROP" in c and "ufw" in c) for c in chains), "firewall", "critical", "firewall is off")
    tables = run("nft", "list", "tables")   # empty: it couldn't look, which isn't the same as off
    lasting(state, "edge", bool(tables) and "jarvis_edge" not in tables, "firewall:containers", "critical", "container firewall is off")
    ssh = run("sshd", "-T")
    lasting(state, "ssh", bool(ssh) and "passwordauthentication no" not in ssh, "password:setting", "critical", "SSH takes passwords again")
    lasting(state, "blind", not all(chains) or not tables or not ssh, "blind", "warning", "security watch can't see the firewall or the SSH settings")
    lasting(state, "funnel", "true" in (re.search(r'"AllowFunnel"\s*:\s*\{([^}]*)\}', run("tailscale", "serve", "status", "--json") or "") or ["", ""])[1], "funnel", "critical", "Tailscale Funnel is on")

    if events:
        try:
            with open(EVENTS) as f:
                lines = f.read().splitlines()[-400:]
        except OSError:
            lines = []
        lines += [json.dumps(e, ensure_ascii=False) for e in events]
        with open(EVENTS + ".new", "w") as f:
            f.write("\n".join(lines) + "\n")
        os.replace(EVENTS + ".new", EVENTS)
        for e in events:
            print(f"{e['level']}: {e['what']}")
    with open(STATE + ".new", "w") as f:
        json.dump(state, f)
    os.replace(STATE + ".new", STATE)
    with open(os.path.join(HOME, "beat"), "w"):
        pass


if __name__ == "__main__":
    sys.exit(main())
