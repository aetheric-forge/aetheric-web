# World Forge participation

The full Campus host reuses the Human Principal journal and existing admission workflow. Enable the World Forge module through normal provisioning. An active registered Human can request participation from My institutional identity. Review the exact World Forge destination in Principal Requests. The shared admission validator allows only external-relations and world-forge. Use matching Web and reviewer versions before accepting requests. No reviewer protocol or service configuration change is included.

## Permissions

Founding and editing each require current World Forge participation and
a separate grant assigned through Admin. Campus resolves the authenticated
principal and sends the participant ID to the pinned module on every check.

| Operation | Authorization |
| --- | --- |
| Found a world | Creator covering the institution |
| Edit Genesis | Contributor for the target world or all worlds |
| Read browser pages | Authenticated visitor by default |
| Read the MCP catalogue | Active participation and the existing catalogue permission |

The host checks founding at navigation and submission. The Genesis write
callback returns the resolved principal ID for attribution only on success.
A missing module, invalid world ID, failed lookup or unavailable journal
denies writes. Neither an old token nor root administration substitutes for
a grant. Revocations apply on the next check. Revoke overlapping grants
separately.

The optional WorldForge__RequireVisitorGroup setting still restricts
browser reads to world-visitor, world-creator or world-contributor.
Keep those group mappings while required by visitor policy. The
WorldForge__CompareGrants flag controls comparisons only.

## Rollout

Deploy with the grant provider from World Forge 0bb630d or a compatible
successor. Confirm current assignments before deployment. After rollout,
test a permitted writer and a participant without the grant. If rollback
is needed, reconcile changes and revocations before restoring an older
host that trusts group claims. Keep writes closed if that would restore
revoked access.
