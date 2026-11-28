#!/usr/bin/env python3
"""Upload a Linux publish archive and run the demo installer over SSH.

This script intentionally takes credentials from command-line/environment so the
password never has to be committed. Requires: pip install paramiko.
"""
import argparse
import os
import sys
import time

try:
    import paramiko
except ImportError:
    print("paramiko is required: python -m pip install paramiko", file=sys.stderr)
    raise


def run(client, command, timeout=1800):
    print(f"\n$ {command}")
    stdin, stdout, stderr = client.exec_command(command, timeout=timeout, get_pty=True)
    for line in iter(stdout.readline, ""):
        print(line, end="")
    code = stdout.channel.recv_exit_status()
    err = stderr.read().decode("utf-8", errors="replace")
    if err.strip():
        print(err, file=sys.stderr)
    if code != 0:
        raise RuntimeError(f"remote command failed ({code}): {command}")
    return code


def ensure_dir(sftp, path):
    parts = [p for p in path.split("/") if p]
    cur = ""
    for part in parts:
        cur += "/" + part
        try:
            sftp.stat(cur)
        except IOError:
            sftp.mkdir(cur)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--host", required=True)
    parser.add_argument("--user", default="root")
    parser.add_argument("--password", default=os.environ.get("DEPLOY_PASSWORD"))
    parser.add_argument("--port", type=int, default=22)
    parser.add_argument("--archive", required=True)
    parser.add_argument("--remote-dir", default="/tmp/mc-logistics-deploy")
    parser.add_argument("--admin-password", default=os.environ.get("ADMIN_PASSWORD", "Admin@123456"))
    parser.add_argument("--app-port", default="8787")
    args = parser.parse_args()
    if not args.password:
        raise SystemExit("--password or DEPLOY_PASSWORD is required")

    client = paramiko.SSHClient()
    client.set_missing_host_key_policy(paramiko.AutoAddPolicy())
    print(f"Connecting {args.user}@{args.host}:{args.port} ...")
    client.connect(args.host, port=args.port, username=args.user, password=args.password,
                   timeout=20, banner_timeout=20, auth_timeout=20, look_for_keys=False,
                   allow_agent=False)
    try:
        run(client, "uname -a && cat /etc/os-release | head -5")
        sftp = client.open_sftp()
        ensure_dir(sftp, args.remote_dir)
        remote_archive = args.remote_dir + "/mc-logistics-linux.tar.gz"
        print(f"Uploading {args.archive} -> {remote_archive}")
        sftp.put(args.archive, remote_archive)
        sftp.close()
        run(client, f"rm -rf {args.remote_dir}/publish && mkdir -p {args.remote_dir}/publish && "
                    f"tar -xzf {remote_archive} -C {args.remote_dir}/publish && "
                    f"chmod +x {args.remote_dir}/publish/*.sh {args.remote_dir}/publish/install.sh || true")
        run(client, f"cd {args.remote_dir}/publish && chmod +x install.sh && "
                    f"ADMIN_PASSWORD='{args.admin_password}' APP_PORT='{args.app_port}' bash install.sh")
        run(client, "systemctl --no-pager --full status logistics-queue.service logistics-api.service | sed -n '1,100p'; "
                    "curl -fsS http://127.0.0.1:8787/api/health; echo; fail2ban-client status sshd || true")
    finally:
        client.close()


if __name__ == "__main__":
    main()
