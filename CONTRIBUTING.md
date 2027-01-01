# Contributing to Bindex

## Workflow

1. Branch from `main`: `feature/<short-name>` for features, `fix/<short-name>` for fixes.
2. Keep each pull request to one change that builds and passes its tests on its own.
3. Open a pull request into `main`. CI must pass before it can merge; `main` is protected.
4. Merge with a merge commit, then delete the branch.

## Commit messages

[Conventional Commits](https://www.conventionalcommits.org/): `feat:`, `fix:`, `docs:`, `chore:`, `test:`, `refactor:`, with a short subject and a bullet-point body when the change needs explaining.

## Before you push

```bash
dotnet build Bindex.slnx -c Release      # zero warnings: warnings are errors
dotnet test Bindex.slnx -c Release
cd web && npm run lint && npm run build  # if the web app changed
```

Database tests need `BINDEX_TEST_POSTGRES`, and SQL Server tests need `BINDEX_TEST_SQLSERVER` (see the README). Without them those tests are skipped locally and run in CI.

## Conventions

- Package versions live only in `Directory.Packages.props`.
- Database changes are EF Core migrations in `src/Bindex.Data/Migrations`.
- Bindex never writes to customer sources: connectors stay read-only.
- Record significant design decisions as an ADR in `docs/adr`.
- Add a line to `CHANGELOG.md` for every user-visible change.

## Releases

Bump the version in `Directory.Build.props`, `web/package.json` and `deploy/helm/bindex/Chart.yaml`, add a `## <version>` section to `CHANGELOG.md`, merge, then push a `v<version>` tag. The release workflow checks the versions, publishes the images and creates the GitHub release.
