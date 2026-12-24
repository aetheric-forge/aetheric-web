# Enable Principal Requests on Vulcan

This is a manual, opt-in production change after the reviewed Web image is deployed. Merging alone leaves decisions disabled. Allow a brief Web restart. The pending request and existing journal stay in place.

## Preflight

1. Confirm the deployed Web revision includes the reviewer and matches the approved image. **Never launch an older Web image with the write mounts.** Verify the organization authorizes Forge administrators to decide registrations, including their own bindings. Keep offline operations if independent approval is required.
2. In a root maintenance shell, hold the delivery lock throughout the change. Verify no pending Web rollout, and keep approvals and offline edits paused. Save the backup location privately. The Compose file contains credentials.

```sh
set -eu
umask 077
exec 9>>/var/lib/aetheric-delivery/controller.lock
flock -n 9
cfg=/etc/aetheric-delivery/web.compose.json
journal=/opt/aetheric/applications/campus-mcp/participation
inbox=/opt/aetheric/applications/campus-web-requests
socket=/opt/aetheric/applications/campus-review-socket
image=$(docker inspect -f '{{.Image}}' docker-web-1)
test "$image" = "$(docker image inspect -f '{{.Id}}' aetheric-web:local)"
test -d "$inbox"
test -f "$journal/participation.json"
stat -c '%u:%g %a %n' "$journal" "$journal/participation.json" "$inbox"
backup=$(mktemp -d /etc/aetheric-delivery/principal-backup-XXXXXXXX)
echo "$backup"
cp -p "$cfg" "$journal/participation.json" "$backup/"
install -d -m 0700 -o root -g root "$socket"
```

Expect root-owned files, journal directory group 1654 mode 0750, journal group 1654 mode 0640, and inbox mode 0700. Check that Web runs as UID 0 and MCP as 1654. Stop on drift. The reviewer runs as UID 0 with primary GID 1654 to retain group read access across atomic replacements. Offline CLI writes can reset permissions. Verify MCP readability after every offline edit.

## Activate

Start exactly one reviewer with the immutable image ID verified above. Its Unix socket trusts the Web process to authenticate administrators and supply their verified issuer and subject. Treat socket access as approval authority. Keep its directory private, separate from the writable inbox. Never publish a port, share the socket with other services or pass Web credentials to the reviewer.

```sh
docker run -d --name campus-principal-reviewer --restart unless-stopped \
  --network none --user 0:1654 --cap-drop ALL --security-opt no-new-privileges \
  --read-only --tmpfs /tmp:rw,nosuid,nodev,size=32m \
  --mount "type=bind,src=$journal,dst=/participation" \
  --mount "type=bind,src=$inbox,dst=/participation-requests" \
  --mount "type=bind,src=$socket,dst=/review" \
  -e Campus__Journal=/participation/participation.json \
  -e Campus__Requests=/participation-requests \
  -e Campus__ReviewSocket=/review/review.sock \
  "$image" --principal-reviewer
```

Wait for `test -S "$socket/review.sock"` and check reviewer logs for a Unix listener. Stop on startup errors. In the root-only Web snapshot, add `"Campus__ReviewSocket": "/review/review.sock"` to `services.web.environment` and append this object to `services.web.volumes`. Preserve all other entries, especially the read-only participation directory, writable request directory and activation volumes.

```json
{"type":"bind","source":"/opt/aetheric/applications/campus-review-socket","target":"/review","read_only":true,"bind":{"create_host_path":false}}
```

```sh
web_compose() { docker compose --env-file /dev/null -p docker -f "$cfg" "$@"; }
web_compose config -q
web_compose up -d --no-build --no-deps --pull never --force-recreate web
curl --retry 10 --retry-connrefused --retry-delay 2 -fsS -o /dev/null http://127.0.0.1:8090/
docker exec docker-web-1 sh -ec 'test -S "$Campus__ReviewSocket" && test -r "$Campus__Journal" && test ! -w "$Campus__Journal" && test -w "$Campus__Requests"'
cmp "$backup/participation.json" "$journal/participation.json"
flock -u 9
```

Sign in and inspect **Administration → Principal Requests**. Verify the existing request and the unbound sponsor appear. Stop before recording any decision during activation. Follow [administrator review](HUMAN-ONBOARDING.md#administrator-review) for the separate binding. After binding verify the same Human ID, Applewood membership and Athena's authenticated MCP resolution. Admission to External Relations is separate.

The reviewer is pinned independently of the Web timer. For reviewer upgrades stop the existing reviewer, retain its container under a different name and launch the reviewed replacement using the new image ID. Never run two reviewers on one socket.

## Rollback

Stop the reviewer with `docker stop campus-principal-reviewer`. Under the same delivery lock restore the saved Web snapshot with `cp -p "$backup/web.compose.json" "$cfg"` if unchanged since activation, or remove only the socket setting and mount if other changes intervened. Revalidate, recreate Web and repeat the HTTP check. Release the lock. Keep the journal and inbox intact. A deployment rollback cannot revoke an approved binding. Escalate an incorrect binding for governed remediation and preserve audit evidence.
