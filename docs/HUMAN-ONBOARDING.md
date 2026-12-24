# Campus Human Principal onboarding

## Sign in and register

Sign out and back in through Keycloak after upgrading. In the full Campus sidebar open **My institutional identity** at `/campus/identity`. Sign-in authenticates through Registry and provisions or reuses the existing Person. The page reads the Person ID from the protected session and resolves the exact validated issuer and subject against the same register used by MCP. It never provisions a Person or creates a Discovery Subject.

1. Check the Person ID. If you have an existing unbound Principal (including a sponsor created during Athena setup), tell the administrator before requesting registration. They can bind the existing Human instead.
2. Request Human Principal registration. Keep the review reference. Refresh after approval to see the durable Principal ID, kind and state.
3. With an active Human and the External Relations module enabled, request participation. Refresh after administrator approval to see the Participant ID and status. Existing admissions, including suspended or retired ones, cannot be replaced through this form.

## Host and review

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
