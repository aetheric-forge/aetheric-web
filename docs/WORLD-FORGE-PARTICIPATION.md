# World Forge participation

The full Campus host reuses the Human Principal journal and existing admission workflow. Enable the World Forge module through normal provisioning. An active registered Human can request participation from My institutional identity. Review the exact World Forge destination in Principal Requests. The shared admission validator allows only external-relations and world-forge. Use matching Web and reviewer versions before accepting requests. No reviewer protocol or service configuration change is included.

## Permissions

| Campus policy | Keycloak group | Realm permission |
| --- | --- | --- |
| WorldForge.Read | world-visitor or either write group | campus:world:read |
| WorldForge.Create | world-creator | campus:world:create |
| WorldForge.Contribute | world-contributor | campus:world:contribute |

Authenticated readers retain access by default. Set WorldForge__RequireVisitorGroup=true to require one of the three groups for reading. Founding and editing are independent and both require active participation. Assign both write groups to enable both. The former WorldForge__ContributorGroup override is retired.

Campus checks the authenticated groups claim against the fixed root group names, accepting a single leading slash. Realm roles document the corresponding permissions for Keycloak consumers. Direct realm role assignments alone do not authorize Campus writes. Use the infrastructure guide docs/operations/world-forge-keycloak.md. Refresh sign-in after group changes.

Founding checks the creator policy on navigation and again on submission. The scoped WorldForge.Contribute delegate checks the contributor policy with a world ID and then resolves the current Principal and participation from the journal. There is no administrator override.

Release the reviewed World Forge revision through the normal module pin process alongside the host. No activation, group assignment, journal edits or deployment are part of this change.
