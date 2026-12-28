# Institutional queries and commands

The full Campus shell exposes its existing workflow service when Campus__ModuleQueries=true.
The public shell has no module workflow listener. Configure the gateway's exact
Campus__WorkflowOwners__<institution-id> HTTPS origin and enable the module.
The owner validates the signed bearer for the Registry issuer and campus-institutions audience,
then resolves active Human or Agentic participation from Campus on every call.
Keep bearer entry and browser authentication separate. See Delivery for listener setup.

## Author a capability

Implement IInstitutionQueries on the pinned IInstitutionFactory. Put an InstitutionQuery
in Queries or an InstitutionCommand in Commands. A command-only factory returns an empty
Queries collection. Declare the same CapabilityDefinition in the template and keep the
institution manifest aligned. Use the bundle ID and a local lowercase letter/digit/hyphen
name starting with a letter or digit. The host qualifies it once. Duplicate names across
kinds, mismatched owners, undeclared definitions, missing policies or handlers and
invalid fields prevent activation. Do not advertise a handler before it is implemented.

For example, a test institution could declare the following contract with its own
AuthorizeAsync method and a read-only application handler.

```csharp
var find = new CapabilityDefinition("lookup", "Read one item by target.");
var contract = new CapabilityContract("sample", find, OperationKind.Query,
    [new("target", FieldType.String), new("limit", FieldType.Integer, false)],
    new("Item", [new("id", FieldType.String), new("revision", FieldType.Integer)]),
    "Sample.Read", "target", "One target per call", AuthorizeAsync);
var query = new InstitutionQuery(contract, ReadAsync);
```

Each handler and policy receives the scoped services, CapabilityRequest and cancellation
token. During discovery Arguments is null. Return eligibility only. Do not place private
identifiers in descriptions, field names, constraints or scopes. During invocation Arguments
is a validated object, including {} for a parameterless query. Check the actual permission
and assignment for the target again. A missing or failed decision cannot run the handler.
Use Actor.ParticipantId for institutional grants and Actor.PrincipalId for principal credit.
Use the verified issuer, subject, client and correlation from Actor. Never bind identity
from inputs. Queries must only call read operations. Commands delegate changes and domain
validation to the application. Declare any operation identifier as a required string,
preserve it unchanged, and describe the retry policy. The gateway does not retry or
route an owner failure to another authority.

Call campus_capabilities with institution. The definition name is the full identifier.
Use campus_query with institution, capability and optional parameters, or campus_execute
with institution, capability and command. Both objects travel as JSON in command_json.
Omit parameters for parameterless queries. Commands always require an object.
The discovery parameters and fields arrays describe inputs and results. Required defaults
to true. Types are string, integer (signed 64-bit), number (finite), boolean and strings
(an array of strings). Keys are case-sensitive identifiers. Omit absent optional fields.
Nulls, duplicate or extra keys and type mismatches fail validation. Output is a named
object or an array of those objects when Many is true. Return web JSON field names.
Domain constraints belong in the institution. Avoid serializing persistence objects.

## Results

Success returns correlation and result. Return ApplicationFailure with a stable public
code such as invalid_title or revision_changed and set Conflict for stale operations.
Use a letter followed by up to 63 letters, digits, dots, underscores or hyphens.
Never encode private data in codes. The gateway returns correlation, error and code
for ApplicationValidation or ApplicationConflict. Older independent owners retain
their existing result envelopes. Module transport errors include correlation and error.

| Error | Meaning |
|---|---|
| Unauthenticated | Invalid bearer or identity. Entry can also reject with HTTP 401 or 403 before dispatch. |
| FailedPrecondition | No active participation for this institution |
| Unavailable | No owner, enabled module or reachable service |
| NotFound | Unregistered operation |
| Unimplemented | Wrong operation kind |
| InvalidArgument | Malformed envelope or JSON |
| OutOfRange | Input does not match the field contract |
| PermissionDenied | Entry or institutional policy denied the operation |
| Internal | Policy, handler or result contract failed |
| DataLoss | Correlation mismatch or unreadable owner response |

Deploy the updated gateway before enabling new handlers. Build modules and Web against
the same Runtime revision. Recompile factories using the former InstitutionQuery constructor.
The protobuf additions are optional on the wire. Old gateways do not interpret application
failure fields. Verify discovery and a read after activating the matched plugin and host.

## Verify with an authorized client

Use the same fresh client token through MCP for each step. Never copy the token into a request body or diagnostic log.

1. Call `campus_whoami(institution="world-forge")` and verify an active participant.
2. Call `campus_capabilities(institution="world-forge")`. With any effective Reader grant expect `world-forge.worlds`. An active participant missing that grant sees an empty list.
3. Call `campus_query(institution="world-forge", capability="world-forge.worlds")`. Expect only world IDs, names and phases. Compare with the same participant’s filtered browser list. Verify a scoped Reader cannot see unrelated worlds.
4. Check existing Governance and External Relations discovery with their authorized principals. Verify a participant in another institution alone cannot discover World Forge data.

A successful catalogue query confirms read access only. Founding and subject creation require separate grants. Game Room actions remain outside this pilot. Game Room is a capability of World Forge. Future campaign operations remain in the world-forge namespace and must check campaign assignments before revealing any private data.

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

### World Forge Reader enforcement

Web verifies active participation on each invocation. Discovery checks for
an effective Reader assignment without listing any world IDs. The catalogue
recomputes the union of current Reader scopes before querying MongoDB.
A general Reader sees all worlds. The parameterless request is unchanged.
Discovery reports WorldForge.Read as the requirement. Missing or unavailable
grants prevent successful access. A failed policy lookup can return Internal.

Genesis adds eight read-only queries. With a scoped Reader, discover
`world-forge.world`, `subjects`, `subject`, `classifications`,
`relationship-types`, `relationships`, `questions` and `decisions` under
the same prefix. Use the pinned institution's GENESIS.md for fields and
paging. Each call must include a readable Genesis world ID as `world`.
For a subject, also pass `id`. For decisions, `id` is the question ID.

Test the packaged module with disposable fixtures in ScopedCatalogueTests.
Both Human and Agentic calls must see only the allowed data, receive the
same denial for inaccessible worlds, and lose access after Reader revocation.
No live participant, grant change or production command is needed.

### World Forge command integration

The Web module owner uses the same Discover, Query and Execute RPCs as
the Admin owner. Admin retains its explicit Governance and External Relations
dispatch. The gateway selects the configured owner by institution. World
Forge registers its commands on the factory, sharing their definitions with
the institution template. The pinned manifest supplies provisioning metadata.

See [World Forge participation](WORLD-FORGE-PARTICIPATION.md) for the test
sequence. When adding an institution, follow these steps.

1. Identify its existing application services, resource IDs, grants and
   concurrency rules. Make the browser and command handlers share those services.
2. Implement IInstitutionQueries on its factory. Add each definition to the
   template and keep the provisioning YAML aligned. Declare typed inputs,
   results, permissions, scope and retry constraints. Use a local slug and let
   Campus qualify it once.
3. Check eligible scope at discovery. At invocation check the actual target
   and enforce grants at the application boundary. Use the Campus-resolved
   participant for access and retain principal credit. Never infer authority
   from a sponsor, operator or administrator relationship.
4. Exercise signed Human and Agentic calls, missing and inactive affiliations,
   direct calls, wrong targets, retries, conflicts and browser readback using
   synthetic fixtures. Check mounting and the existing Admin owner.
5. Publish the module before updating the Web manifest and gitlink and the
   Admin provisioning revision and gitlink. Verify bundle hashes, owner routing
   and database privileges. Deployment and production grants are separate decisions.
