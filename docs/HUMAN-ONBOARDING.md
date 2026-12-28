# Campus Human Principal onboarding

## Sign in and register

Sign out and back in through Keycloak after upgrading. In the full Campus sidebar open **My institutional identity** at `/campus/identity`. Sign-in authenticates through Registry and provisions or reuses the existing Person. The page reads the Person ID from the protected session and resolves the exact validated issuer and subject against the same register used by MCP. It never provisions a Person or creates a Discovery Subject.

1. Check the Person ID. If you have an existing unbound Principal (including a sponsor created during Athena setup), tell the administrator before requesting registration. They can bind the existing Human instead.
2. Request Human Principal registration. Keep the review reference. Refresh after approval to see the durable Principal ID, kind and state.
3. With an active Human, request participation separately for each enabled institution (World Forge, Library or External Relations). Refresh after administrator approval to see the Participant ID and status. Existing admissions, including suspended or retired ones, cannot be replaced through this form.

## Administrator review

Open **Administration → Principal Requests** at `/campus/admin/principals` in administrator mode. The existing administrator policy protects both the page and the decision service. The [Vulcan activation guide](VULCAN-PRINCIPAL-REVIEW.md) enables the isolated reviewer. Without it the queue is read-only. The pilot permits an administrator to review their own request. Enable it only where that delegation is authorized.

1. Match the request reference, exact issuer and Keycloak subject against trusted records. A message identifies a match to your own session. A display name alone cannot establish ownership.
2. To claim an existing sponsor, select **Bind existing Human** for the verified Principal. Check the ID, Applewood participation and sponsored agent. Only active Humans without any binding appear. Confirm the verification checkbox and choose **Record decision**. This appends only a binding. The existing Participant, sponsor, operator and agent records stay intact. There is no interactive undo.
3. Choose **Create a new Human** only for someone without an existing Principal. To refuse a proposal choose **Decline request**. The applicant sees a decline until resubmission. Declines do not change the journal.
4. Reopen **My institutional identity** and check the resulting ID. Request each institution separately. Review the resulting admission request against the authorized Principal and select **Approve participation** if appropriate.

Every approval rechecks the exact proposal, journal revision and allowed change shape under locks. Approved journal entries record the reviewer's issuer and subject. A declined proposal leaves a private receipt beside the inbox file. The latest decline replaces the previous receipt for that reference. Refresh after a conflict or connection failure and verify the journal before retrying. Invalid, stale or partially processed files need offline reconciliation.

## Sponsored agent admission

Deploy matching Campus and reviewer images. The Campus host checks administrator mode and the enabled target module. The private reviewer socket trusts only that host. The form requires a successful capability check and stays unavailable with an older reviewer. Human approvals continue using the existing decision endpoint.

1. In **Administration → Principal Requests**, find **Sponsored agent admission** and the target institution. Library and World Forge each work independently of External Relations. Approve the human sponsor’s participation in the target institution first.
2. Verify the existing active agent's Principal ID against its authenticated Campus identity. Check its other affiliations for context. Existing admissions show their state and cannot be replaced here.
3. Enter the display name and choose an active human sponsor in this institution. Optionally select an active operator from the same institution. Check the participant IDs and confirm authority before submitting.
4. Record the new Participant ID. Verify it with the agent's own authenticated `campus_whoami` for the target institution. The Principal ID must be unchanged. A conflict or lost response requires a refresh before retrying.

The reviewer appends one admission under the journal lock. This workflow never creates a principal, changes an identity binding or grants a role. World Forge creation requires institution-wide Reader and Creator grants. Editing requires Reader and Contributor grants covering the target world. Both require active participation. MCP identity resolution alone does not provide a World Forge editing tool.

## Host and offline review

Use the [runtime participation runbook](../runtime/docs/CAMPUS-PARTICIPATION.md) for the single-host pilot. Configure the full web host with absolute paths.

- `Campus__Journal` points to the existing participation.json shared with MCP. Mount its directory read-only, with read access to atomically replaced files. Missing or invalid journals fail closed.
- `Campus__Requests` points to a separate private persistent directory writable by the web process and accessible to authorized reviewers. Use a local filesystem supporting exclusive locks and atomic rename. Keep both directories outside static assets. Protect backups and limit retention of sensitive identity data.

Only authorized administrators may apply changes. Review each reference.json as untrusted input. Copy it to an administrator-controlled private location before inspecting it. Never automatically process the inbox.

- Verify the person and exact issuer and subject independently with Keycloak. Check for an existing Human, alternate bindings and sponsor history. A new registration should contain only one fresh Human registration and its matching binding. For an existing Human prepare only a verified bind change for that ID. Never rebind Athena.
- For admission verify the requester owns the active Human Principal, institutional approval and the deployed institution ID. Expect only one admit for `external-relations` with a fresh Participant ID and null sponsor and operator. Check the display name.
- From the runtime checkout apply the reviewed private copy with the existing administrator tool and current entry count. Recheck stale requests against current state.

```sh
dotnet src/Tools/Aetheric.Campus.Admin/bin/Release/net10.0/Aetheric.Campus.Admin.dll \
  "${CAMPUS_DIR:?}" "${EXPECTED_REVISION:?}" < "${REVIEWED_COPY:?}"
```

Archive the processed inbox JSON outside the inbox. Leave lock files in place. The journal takes precedence over proposals. Removing an unapproved proposal permits resubmission. Communicate declines separately because the journal has no request decision record. Repeated requests reuse one proposal per binding or Principal and office. Replay rejects duplicate bindings and admissions atomically.

## Genesis Centre readiness

Verify independent active contexts for the human and Athena for the same institution using the page and Athena's authenticated campus_whoami. Confirm different Principal and Participant IDs and unchanged agent sponsorship. Do not use another actor's credentials.

The deployment identifies External Relations as a Federation office. The page displays that ownership for the matching admission. There is no separate faculty or division assignment in the participation contract. Governance must define any independent appointment, delegated approval, and activity mandates. The web workspace still requires ExternalRelations.Administrator. MCP identity resolution alone cannot perform Discovery or outreach. Verify each actor's permissions through approved activity services before any Genesis Centre work. No outreach is authorized by registration.
