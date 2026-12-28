# World Forge participation

The full Campus host reuses the Human Principal journal and existing admission workflow. Enable the World Forge module through normal provisioning. An active registered Human can request participation from My institutional identity. Review the exact World Forge destination in Principal Requests. The shared admission validator allows only external-relations and world-forge. Use matching Web and reviewer versions before accepting requests. No reviewer protocol or service configuration change is included.

## Permissions

Reading, founding and editing each require current World Forge participation and
a separate grant assigned through Admin. Campus resolves the authenticated
principal and sends the participant ID to the pinned module on every check.

| Operation | Authorization |
| --- | --- |
| Found a world | Institution-wide Reader and Creator |
| Edit Genesis | Reader and Contributor, each covering the target world |
| Browse or discover the catalogue | At least one effective Reader grant |
| Read a world | Reader for the target world or all worlds |

The host checks founding at navigation and submission. The module checks
again before insertion. Browser operations resolve the authenticated
session through the scoped `WorldForge.Caller` callback. The callback
validates the OpenIdConnect identity and active World Forge participation.
MCP resolves the same actor fields through the institutional dispatcher.
Use the participant ID for assignments and the principal ID for credit.

`WorldForge.Browse` permits entry to the filtered catalogue. It authorizes
no individual record. `WorldForge.Read` without a target still requires
an institution-wide Reader assignment. For a scoped read, pass the world
ID as the resource. `WorldForge.Found` combines the two institution-wide
requirements. The module applies the current grants again at each operation.
A missing module, invalid world ID, failed lookup or unavailable journal
denies access. Revoke overlapping grants separately.

For local integration tests, build the pinned module bundle and set
`WORLD_GRANTS_TEST_MONGO=1` only with a disposable MongoDB on loopback port
37029. The catalogue tests create temporary databases with database-local readWrite users
and exercise signed Human and Agentic calls over HTTP MCP and in-process gRPC.
The World Forge tests also render the existing Razor workspace after creation.

## Synthetic acceptance walkthrough

Use a synthetic participant already admitted to World Forge with Reader and
Contributor covering a test Genesis world. Use institution `world-forge` on
every call. No database or administration step belongs in this walkthrough.

1. Resolve `campus_whoami` and check the active principal and participant.
2. Use `campus_capabilities` to confirm `world-forge.create-subject`.
3. Call `campus_query` for `world-forge.worlds`, select the test world, then
   query `world-forge.world` with its ID in `parameters.world`.
4. Call `campus_execute` for `world-forge.create-subject` with `command.world`,
   a fresh UUID in `command.operationId`, `command.name` and optional `command.summary`.
5. Compare receipt principal and participant with step 1 as UUIDs. Query
   `world-forge.subject` with the receipt world and id. Check the name,
   revision and `createdByCaller`. Refresh the same world in the browser.
6. Repeat with the same command to verify the receipt. Reuse with changed
   content must conflict. Verify a Reader alone cannot execute the command.

With institution-wide Reader and Creator, `world-forge.found-world` accepts
operationId, name and premise. The resulting world still needs separate
Contributor coverage for edits. The owner needs insert and index creation
privileges in the institution database. Keep the existing scoped credentials
and verify these privileges before rollout.

## Rollout

Publish the World Forge commit first. Verify that the Web gitlink and module manifest reference that commit. Rebuild and deploy the module together with the matching Runtime and Web host as described in [MODULE-QUERIES.md](MODULE-QUERIES.md). Confirm current assignments before deployment. After rollout,
test a permitted reader and writer and a participant without the grant. If rollback
is needed, reconcile changes and revocations before restoring an older
host that trusts group claims. Keep writes closed if that would restore
revoked access.
