#!/bin/sh
# A NAS to test against: OpenSSH's own server, run as an ordinary user. It's SFTP only, lets in whoever holds one key,
# and lands them in a folder laid out like our NAS's. Only this PC can reach it. Ctrl+C unplugs it.
#   sh tools/test-nas.sh <folder> <port> <public key file>
# The folder is made if it isn't there, and its path can't have a space in it. It keeps the host key, so the same NAS
# comes back the next time. What's printed goes in keys\secrets.json, beside "Tmdb".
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

# In this shell's place, so Ctrl+C reaches it. Its log comes out here.
exec /usr/sbin/sshd -D -e -f "$folder/etc/sshd_config"
