# Read-only institutional queries

An enabled, pinned institution factory can implement IInstitutionQueries. Each query references a capability from its own template, declares its output and required effective realm permission and supplies a handler. Campus uses the verified bundle ID as the namespace. Registration runs inside existing module activation, so a failed managed activation removes its registrations. The public shell never exposes the gRPC service.

The full shell opts in through `Campus__ModuleQueries=true`. See the Delivery repository's private listener instructions. Web validates the bearer signature, expiry, Registry issuer, dedicated `campus-institutions` audience and the entry rule below. It resolves active institutional participation for every call. Discovery filters by effective realm roles. Query repeats authorization and passes the resolved identity, participant and correlation to the owning handler. The pilot supports no parameters or commands. The browser sign-in scheme remains separate.

## Verify with an authorized client

Use the same fresh client token through MCP for each step. Never copy the token into a request body or diagnostic log.

1. Call `campus_whoami(institution="world-forge")` and verify an active participant.
2. Call `campus_capabilities(institution="world-forge")`. With `campus:world:read` expect `world-forge.worlds`. An active participant missing that role sees an empty list.
3. Call `campus_query(institution="world-forge", capability="world-forge.worlds")`. Expect only world IDs, names and phases. Compare against the catalogue, including Istren if present.
4. Check existing Governance and External Relations discovery with their authorized principals. Verify a participant in another institution alone cannot discover World Forge data.

A successful catalogue query confirms read access only. Editing, founding and Game Room actions are outside this pilot. Game Room is a capability of World Forge. Future campaign operations remain in the world-forge namespace and must check campaign assignments before revealing any private data.

## Root administration

The existing Keycloak `/forge-admins` group retains administrative authority.
The signed `groups` claim accepts the exact values `/forge-admins` and
`forge-admins`. Configure full paths on the browser ID token and both
bearer audiences so nested groups remain distinguishable. Verify tokens
before rollout. A similarly named realm role provides no override.

The group satisfies browser and bearer entry independently of
`campus-member` and `campus:identity:read`. Other bearer callers still
need identity read. Signature, issuer, audience, expiry and authenticated
identity checks remain in force. Refresh credentials after group changes
and close old sessions and interactive circuits for urgent removals.

The WorldForge.Administer policy requires this group independently of
participant state, local grants and development administrator settings.
Administrative actions retain the operator's own identity. Entry confers
no campaign assignment or participant credit. Catalogue and creative
operations keep their existing checks.

## Staging the Campus entry role

Set `Campus__RequireMemberRole=true` on both full Web and Campus MCP and
restart them together only after reviewing the Infrastructure campus-entry
inventory. The default is off. Verify the exact `campus-member` role in
`realm_access.roles` on the validated browser **ID token** and both bearer
audiences. Configure the browser mapper before enabling. Only the root group
can enter without the role. Preserve the existing group mapper and operation
permissions during migration.

For ordinary callers, full Campus sign-in returns 403 before registration for a missing role.
Existing unverified cookies require fresh sign-in. Verified tickets use
the ID token lifetime without sliding renewal. Restart all instances to
close existing interactive circuits. Already issued credentials can retain
membership until expiry and open circuits can outlive the cookie. For urgent
removal revoke sessions and close affected circuits. Continue checking
institutional participation per operation. Public-only sign-in is unchanged.

Test both a member and an identity-only caller through each audience.
Membership alone must never enable a query. If a mapper loses the role,
pause rollout and reconcile removals before reverting both switches.

### Comparing decisions before activation

Leave enforcement disabled and set `Campus__CompareMemberRole=true` in Web
and MCP. The Campus.Entry category warns on full browser sign-in without
the role and on bearer requests that have identity read but lack membership.
These checks measure token claims. They cannot enumerate dormant users.

Set `WorldForge__CompareReadParticipation=true` on Web to compare the
current browser read policy with active participation. This covers every
page protected by WorldForge.Read, including details and Genesis. A browser
read includes more data than the MCP summary. Review each surface separately.
For MCP, only active participants reach the catalogue comparison. Discovery
and direct queries log the existing read permission and participation
without invoking the handler for comparison. Earlier denials stay in place.

Both comparisons default off. Inspect structured LegacyAllowed and
ActiveParticipant values at Information level. A mismatch indicates a
potential gain or loss. Investigate unavailable checks separately. No user
IDs, tokens or catalogue data are included in comparison messages. These
observations do not assign roles or change catalogue authorization.

### Comparing internal World Forge assignments

After installing a World Forge module that provides the keyed
`WorldForge.Allows` delegate, enable `WorldForge__CompareGrants=true`
on Web. Default off. This includes the read participation comparison and
compares legacy access with internal grants for browser Read, Create and
Contribute, plus MCP catalogue discovery and query. The host supplies
the resolved participant ID. Only contribution carries a world ID today.
The general browser policy and unfiltered catalogue require an
institution-wide Reader in this comparison. A scoped Reader alone cannot
authorize all records. Resource-specific reads need filtering before cutover.

Review LegacyAllowed and GrantAllowed together by channel and action.
Creator and Contributor grants decide writes regardless of this setting.
Missing or unavailable grants deny writes. Browser reading and MCP
catalogue queries retain the existing policies during comparison.
The lookup never writes grants. See [World Forge participation](WORLD-FORGE-PARTICIPATION.md).
