#!/bin/sh
# Requires the .NET 11 SDK and the host's Native AOT compiler toolchain.
# Run without arguments for the checked-in fixtures, or pass a replay and song folder.
set -eu
if [ "$#" -ne 0 ] && [ "$#" -ne 2 ]; then
    echo "Usage: $0 [replay-file song-folder]" >&2
    exit 2
fi

here=$(CDPATH='' cd "$(dirname "$0")" && pwd)
out="$here/.artifacts/native"
dotnet publish "$here/ReplayCli.csproj" -c Release -p:PublishAot=true -o "$out"

for replay in "$here"/../YARG.Core.UnitTests/Replays/Fixtures/Vocals/*.replay; do
    case "$replay" in
        *-metadata.replay)
            # The CLI requires gameplay data. Older files must still be recognized.
            if result=$("$out/ReplayCli" read "$replay") || ! echo "$result" | grep -q 'Read Result: MetadataOnly'; then
                echo "Expected metadata only for $replay" >&2
                exit 1
            fi
            ;;
        *)
            "$out/ReplayCli" read "$replay" > /dev/null || {
                echo "Native replay read failed for $replay" >&2
                exit 1
            }
            ;;
    esac
done
echo "Native replay fixture checks passed."

if [ "$#" -eq 2 ]; then
    "$out/ReplayCli" verify "$1" --song "$2"
fi
