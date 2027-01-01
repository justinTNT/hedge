# Hedge

F# full-stack web framework compiled to JavaScript via Fable.

## Structure

- `packages/hedge/` — framework (Hedge core, Admin client, Gen source)
- `apps/microblog/` — golden model app (reference implementation)

## Scaffold a new app

```bash
dotnet run --project packages/hedge/src/Gen/Scaffold.fsproj -- <app-name>
cd apps/<app-name>
npm install
npm run gen
npm run dev
```

## Common commands (run from app dir)

- Generate code: `npm run gen`
- Build server: `dotnet build src/Server/Server.fsproj`
- Build client: `dotnet build src/Client/Client.fsproj`
- Build admin: `dotnet build ../../packages/hedge/src/Admin/Admin.fsproj`
- Dev server: `npm run dev`
- Deploy: `npm run deploy`

## Test

```bash
./test.sh
```

Regenerates every app and module (committed generated code must come out byte for byte),
compiles every app's server and client, runs the framework's fixtures and Native Plants' tests,
then scaffolds a new app, builds it and sends requests through its Worker. It ends with
"All tests passed." It does not start any checked-in app's Worker or open a page.
