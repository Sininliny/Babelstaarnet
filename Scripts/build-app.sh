#!/bin/zsh

set -euo pipefail

project_dir="$(cd "$(dirname "$0")/.." && pwd)"
configuration="${CONFIGURATION:-release}"
app_dir="$project_dir/dist/Babelstaarnet.app"
binary_dir="$app_dir/Contents/MacOS"
resource_dir="$app_dir/Contents/Resources"
module_cache="$project_dir/.build/module-cache"

cd "$project_dir"
mkdir -p "$module_cache"
env \
    CLANG_MODULE_CACHE_PATH="$module_cache" \
    SWIFTPM_MODULECACHE_OVERRIDE="$module_cache" \
    swift build \
    --disable-sandbox \
    -debug-info-format none \
    -c "$configuration" \
    --product Babelstaarnet

binary_path="$(
    env \
        CLANG_MODULE_CACHE_PATH="$module_cache" \
        SWIFTPM_MODULECACHE_OVERRIDE="$module_cache" \
        swift build \
        --disable-sandbox \
        -c "$configuration" \
        --show-bin-path
)/Babelstaarnet"

# Assembled from nothing each time. Copying over the last bundle kept whatever
# it held that this build does not, sealed it into the new signature, and left
# the app showing the old bundle's date in Finder.
rm -rf "$app_dir"
mkdir -p "$binary_dir" "$resource_dir"
cp "$binary_path" "$binary_dir/Babelstaarnet"
cp "$project_dir/Resources/Info.plist" "$app_dir/Contents/Info.plist"
iconset_dir="$project_dir/.build/Babelstaarnet.iconset"
mkdir -p "$iconset_dir"
env \
    CLANG_MODULE_CACHE_PATH="$module_cache" \
    SWIFTPM_MODULECACHE_OVERRIDE="$module_cache" \
    swift "$project_dir/Scripts/generate-app-icon.swift" "$iconset_dir"
iconutil \
    -c icns \
    "$iconset_dir" \
    -o "$resource_dir/Babelstaarnet.icns"
mkdir -p "$resource_dir/LocalEngines"
mkdir -p "$resource_dir/LanguagePacks"
cp "$project_dir/Resources/LanguagePacks/catalog.json" "$resource_dir/LanguagePacks/catalog.json"
cp "$project_dir/Resources/LanguagePacks/catalog.json" "$resource_dir/LocalEngines/language-catalog.json"
cp "$project_dir/Resources/LocalEngines/language_support.py" "$resource_dir/LocalEngines/language_support.py"
cp "$project_dir/Scripts/install-language-support.sh" "$resource_dir/LocalEngines/install-language-support.sh"
cp "$project_dir/Resources/LocalEngines/argos_bridge.py" \
    "$resource_dir/LocalEngines/argos_bridge.py"
cp "$project_dir/Scripts/install-local-engines.sh" \
    "$resource_dir/LocalEngines/install-local-engines.sh"
cp "$project_dir/Resources/LocalEngines/gloss_bridge.py" \
    "$resource_dir/LocalEngines/gloss_bridge.py"
cp "$project_dir/Scripts/install-contextual-glosses.sh" \
    "$resource_dir/LocalEngines/install-contextual-glosses.sh"

signing_identity="${SIGNING_IDENTITY:-}"

# Nothing under Resources is code — the local-engine files are Python and
# shell scripts — so there is no nested bundle to sign and
# --deep, which Apple no longer recommends for signing, has nothing to reach.
if [[ -n "$signing_identity" ]]; then
    codesign \
        --force \
        --options runtime \
        --timestamp \
        --sign "$signing_identity" \
        "$app_dir"
    echo "Signed with $signing_identity"
else
    codesign \
        --force \
        --sign - \
        --requirements '=designated => identifier "dev.sinin.babelstaarnet"' \
        "$app_dir"
    echo "Ad-hoc signed with a stable designated requirement for local TCC access."
fi

echo "Built $app_dir"
