#!/bin/sh
# A NAS to test against: OpenSSH's own server, run as an ordinary user. It's SFTP only, lets in whoever holds one key,
# and lands them in a folder laid out like our NAS's. Only this PC can reach it. Ctrl+C unplugs it, and cuts off any
# connection that's open.
#   sh tools/test-nas.sh <folder> <port> <public key file>
# The folder is made if it isn't there. Its path can't have a space in it, and in WSL it has to be on Linux's own disk,
# such as ~/test-nas: on Windows' disk everyone may read the host key, so the server won't use it. The folder keeps that
# key, so the same NAS comes back the next time. What's printed goes in keys\secrets.json, beside "Tmdb".
set -eu
usage='usage: sh tools/test-nas.sh <folder> <port> <public key file>'
folder=${1:?$usage}
port=${2:?$usage}
client=${3:?$usage}

mkdir -p "$folder/etc" "$folder/files/backups" "$folder/files/catalog/thumbs"
folder=$(cd "$folder" && pwd)
hostkey=$folder/etc/host_ed25519
[ -f "$hostkey" ] || ssh-keygen -q -t ed25519 -N '' -C test-nas -f "$hostkey"
cp "$client" "$folder/etc/client.pub"

# UsePAM and StrictModes are off because an ordinary user can't use the first, and the second minds who owns /tmp.
cat > "$folder/etc/sshd_config" << EOF
Port $port
ListenAddress 127.0.0.1
HostKey $hostkey
AuthorizedKeysFile $folder/etc/client.pub
AuthenticationMethods publickey
UsePAM no
StrictModes no
PidFile none
Subsystem sftp internal-sftp
ForceCommand internal-sftp -d $folder/files
DisableForwarding yes
PermitTTY no
EOF

cat << EOF
"Nas": {
  "Host": "127.0.0.1",
  "Port": $port,
  "User": "$(id -un)",
  "HostKeySha256": "$(ssh-keygen -l -f "$hostkey" | sed 's/.*SHA256:\([^ ]*\).*/\1/')"
}
EOF

# Every open connection has a process of its own that Ctrl+C doesn't reach, so those are stopped here. The log comes out
# in this window.
/usr/sbin/sshd -D -e -f "$folder/etc/sshd_config" &
server=$!
trap 'kill "$server" $(pgrep -P "$server"); wait' HUP INT TERM
wait "$server"
