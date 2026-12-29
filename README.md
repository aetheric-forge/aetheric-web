# aetheric-web
[Campus Human Principal onboarding and administrator review](docs/HUMAN-ONBOARDING.md).
[Vulcan administrator review activation](docs/VULCAN-PRINCIPAL-REVIEW.md).

Service configuration and credential migration: [hierarchical service configuration](docs/architecture/service-configuration.md).

Parallel You is loaded into the existing web shell through its pinned Git definition and
institution plugin. See [the loading contract](docs/architecture/parallel-you-module.md#git-backed-web-shell-loading).

```bash
git submodule update --init --recursive
python3 scripts/build-institution-modules.py
dotnet test tests/AethericForge.Web.Tests --configuration Release
docker build -t aethericforge-web:local .
```

The module builder checks all selected revisions first, then restores the module and
asset-host projects together before publishing. For a focused rebuild use
`python3 scripts/build-institution-modules.py --module world-forge`.
The generated solution lives under `.module-build/` and is recreated each time.

GitHub Actions reuses the NuGet package directory across builds. Project and dependency
file changes rotate the cache key and the previous cache can supply unchanged packages.
Both Docker builds require BuildKit and reuse a package cache on the same builder.
A fresh runner or builder can always restore from scratch. Compiled modules, project
assets and test results are rebuilt from the checked-out sources.

The module bundle must be built before running or publishing the shell with Parallel You enabled.

Library, Archive, and Decisions also use pinned Git-backed modules. See
[the module registry, ownership, and configuration](docs/architecture/git-institution-modules.md).

Operations and Talent management workspaces use the existing campus institutions. See
[their routes, access, and persistence](docs/architecture/operations-talent.md).

## Container CA trust

Images use the base image's system trust store. Keep private roots outside the
build context. For internal TLS, mount the deployment's public root certificate
read-only under `/usr/local/share/ca-certificates/` with a `.crt` extension
and run `update-ca-certificates` before starting the process. Never mount the
CA private key.

Web Compose already does this with `STEP_CA_ROOT_CERT` (default
`/opt/aetheric/platform/pki/root_ca.crt`). The activation image runs
`update-ca-certificates` at startup and needs the same mount for private TLS.
Build the institution bundles before the Web image with
`python3 scripts/build-institution-modules.py`.
