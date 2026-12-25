# Read-only institutional queries

An enabled, pinned institution factory can implement IInstitutionQueries. Each query references a capability from its own template, declares its output and required effective realm permission and supplies a handler. Campus uses the verified bundle ID as the namespace. Registration runs inside existing module activation, so a failed managed activation removes its registrations. The public shell never exposes the gRPC service.

The full shell opts in through `Campus__ModuleQueries=true`. See the Delivery repository's private listener instructions. Web validates the bearer signature, expiry, Registry issuer, dedicated `campus-institutions` audience and `campus:identity:read`. It resolves active institutional participation for every call. Discovery filters by effective realm roles. Query repeats authorization and passes the resolved identity, participant and correlation to the owning handler. The pilot supports no parameters or commands. The browser sign-in scheme remains separate.

## Verify with an authorized client

Use the same fresh client token through MCP for each step. Never copy the token into a request body or diagnostic log.

1. Call `campus_whoami(institution="world-forge")` and verify an active participant.
2. Call `campus_capabilities(institution="world-forge")`. With `campus:world:read` expect `world-forge.worlds`. An active participant missing that role sees an empty list.
3. Call `campus_query(institution="world-forge", capability="world-forge.worlds")`. Expect only world IDs, names and phases. Compare against the catalogue, including Istren if present.
4. Check existing Governance and External Relations discovery with their authorized principals. Verify a participant in another institution alone cannot discover World Forge data.

A successful catalogue query confirms read access only. Editing, founding and Game Room actions are outside this pilot. Game Room is a capability of World Forge. Future campaign operations remain in the world-forge namespace and must check campaign assignments before revealing any private data.
