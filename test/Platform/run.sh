#!/bin/sh
set -eu
cd "$(dirname "$0")/../.."
dotnet fable apps/music/src/Server/Server.fsproj -o test/Platform/dist --noCache
node --test test/Platform/platform.test.mjs
