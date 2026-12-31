#!/usr/bin/env bash
# Linux. Run from any directory. --aot additionally requires the platform NativeAOT toolchain.
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd -P)"
cd "$root"
work="$(mktemp -d "${TMPDIR:-/tmp}/wyciag-consumer.XXXXXXXX")"
trap 'if [[ -d "$work" && ! -L "$work" && "$work" == */wyciag-consumer.???????? ]]; then rm -r -- "$work"; fi' EXIT
dotnet pack src/Wyciag -c Release --disable-build-servers -m:1 -o "$work/feed"
packages=("$work"/feed/Wyciag.*.nupkg)
[[ "${#packages[@]}" == 1 && -f "${packages[0]}" ]]
file="${packages[0]}"
version="$(basename "$file" .nupkg)"
version="${version#Wyciag.}"
unzip -p "$file" Wyciag.nuspec >"$work/package.xml"
if grep -q '<dependency ' "$work/package.xml"; then
    echo "Unexpected dependency in library package." >&2
    exit 1
fi
for tfm in net10.0 net11.0; do
    unzip -p "$file" "lib/$tfm/Wyciag.dll" >"$work/$tfm.dll"
    test -s "$work/$tfm.dll"
    unzip -p "$file" "lib/$tfm/Wyciag.xml" >"$work/$tfm.xml"
    test -s "$work/$tfm.xml"
done

mkdir "$work/app"
cp eng/consumer/Program.cs "$work/app/"
cd "$work/app"
cat > Consumer.csproj <<PROJECT
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFrameworks>net10.0;net11.0</TargetFrameworks>
    <LangVersion>14</LangVersion>
    <OutputType>Exe</OutputType>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Wyciag" Version="[$version]" />
  </ItemGroup>
</Project>
PROJECT

# Resolve the tested package only from the feed built above. Allow SDK tooling on the AOT path.
cat > NuGet.Config <<'SOURCES'
<configuration>
  <packageSources>
    <clear />
    <add key="local" value="../feed" />
    <add key="sdk" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="local"><package pattern="Wyciag" /></packageSource>
    <packageSource key="sdk">
      <package pattern="Microsoft.*" />
      <package pattern="runtime.*" />
    </packageSource>
  </packageSourceMapping>
</configuration>
SOURCES
export NUGET_PACKAGES="$work/packages"
dotnet build -c Release --disable-build-servers -m:1
for tfm in net10.0 net11.0; do
    cmp "$work/$tfm.dll" "bin/Release/$tfm/Wyciag.dll"
    dotnet "bin/Release/$tfm/Consumer.dll" "$root/tests/Wyciag.Tests/Samples"
done
if [[ "${1:-}" == "--aot" ]]; then
    dotnet publish -c Release --disable-build-servers -m:1 -f net11.0 -r linux-x64 -p:PublishAot=true -o "$work/publish"
    "$work/publish/Consumer" "$root/tests/Wyciag.Tests/Samples"
fi
