#!/usr/bin/env bash
# Installs the worker as a systemd service on a Linux VM.
# Usage: sudo ./install-systemd.sh <publish-dir> [listen-port]
#   publish-dir  output of: dotnet publish samples/MedIO.Mllp.Worker -c Release -r linux-x64 --self-contained
# Put settings in /etc/medio-mllp/medio-mllp.env (MedIO__Mllp__... and secrets); this script never writes secrets.
set -euo pipefail

publish_dir="${1:?usage: install-systemd.sh <publish-dir> [listen-port]}"
port="${2:-2575}"
install_dir=/opt/medio-mllp
config_dir=/etc/medio-mllp
state_dir=/var/lib/medio-mllp

[[ $EUID -eq 0 ]] || { echo "run as root" >&2; exit 1; }
[[ -x "$publish_dir/MedIO.Mllp.Worker" ]] || { echo "$publish_dir/MedIO.Mllp.Worker not found; publish self-contained for linux-x64" >&2; exit 1; }

id -u medio-mllp >/dev/null 2>&1 || useradd --system --no-create-home --shell /usr/sbin/nologin medio-mllp
install -d -o root -g root -m 0755 "$install_dir"
install -d -o root -g medio-mllp -m 0750 "$config_dir"
install -d -o medio-mllp -g medio-mllp -m 0750 "$state_dir"

# Replace the files; keep the old version beside it so a bad deploy can roll back.
if [[ -d "$install_dir" && -n "$(ls -A "$install_dir")" ]]; then
  rm -rf "$install_dir.previous"
  cp -a "$install_dir" "$install_dir.previous"
fi
cp -a "$publish_dir"/. "$install_dir"/
chmod 0755 "$install_dir/MedIO.Mllp.Worker"

if [[ ! -f "$config_dir/medio-mllp.env" ]]; then
  cat > "$config_dir/medio-mllp.env" <<ENV
# Fill in before starting. Double underscores nest. Do not commit this file.
MedIO__Mllp__Partners__SamplePartner__Listen=0.0.0.0:${port}
MedIO__Mllp__Partners__SamplePartner__Transport=MutualTls
MedIO__Mllp__Partners__SamplePartner__CertificateRef=mllp-server
MedIO__Mllp__Partners__SamplePartner__Feeds__Results__Preset=Results
MedIO__KeyVault__VaultUri=
APPLICATIONINSIGHTS_CONNECTION_STRING=
ENV
  chown root:medio-mllp "$config_dir/medio-mllp.env"
  chmod 0640 "$config_dir/medio-mllp.env"
fi

install -m 0644 "$(dirname "$0")/medio-mllp.service" /etc/systemd/system/medio-mllp.service
systemctl daemon-reload
systemctl enable medio-mllp.service
echo "Installed. Edit $config_dir/medio-mllp.env, then: systemctl start medio-mllp"
echo "Open TCP $port in the NSG (see nsg.bicep) and the VM firewall."
