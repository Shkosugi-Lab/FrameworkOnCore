# Writes a third-party sample's project file and packages.config (samples/thirdparty/<Name>/<Name>.csproj: a .NET
# Framework 4.8 Web Forms project, old style, as Visual Studio made them) from the files in its folder and the packages
# named: the pages, their code-behind and Web.config are written by hand, the project around them is always the same.
#
#   python -I samples/thirdparty/new-sample.py ElmahProbe elmah.corelibrary=1.2.2:lib elmah=1.2.2
#   python -I samples/thirdparty/new-sample.py NpgsqlProbe Npgsql=4.1.14:lib/net461 System.Memory=4.5.4 --framework System.Data,System.Transactions
#
# <id>=<version>[:<folder>[:<dll>,<dll>]]: a package of packages.config; with a folder (of the package: lib/net45), its
# DLLs there (or the ones named) are referenced with a HintPath (..\packages\<id>.<version>\...). The packages are
# fetched from nuget.org into samples/thirdparty/packages (not committed) to list their DLLs.
import io, os, sys, urllib.request, zipfile

here = os.path.dirname(os.path.abspath(__file__))
name = sys.argv[1]
framework = ["System", "System.Core", "System.Configuration", "System.Data", "System.Web", "System.Web.Extensions", "System.Xml"]
packages = []
arguments = sys.argv[2:]
while arguments:
    argument = arguments.pop(0)
    if argument == "--framework":
        framework += arguments.pop(0).split(",")
        continue
    identity, _, folder = argument.partition(":")
    package_id, version = identity.split("=")
    folder, _, dlls = folder.partition(":")
    packages.append((package_id, version, folder, dlls.split(",") if dlls else None))

references = []
for package_id, version, folder, dlls in packages:
    target = os.path.join(here, "packages", f"{package_id}.{version}")
    if not os.path.isdir(target):
        lower = package_id.lower()
        data = urllib.request.urlopen(f"https://api.nuget.org/v3-flatcontainer/{lower}/{version}/{lower}.{version}.nupkg").read()
        zipfile.ZipFile(io.BytesIO(data)).extractall(target)
    if not folder:
        continue
    directory = os.path.join(target, *folder.split("/"))
    for dll in sorted(dlls or [f for f in os.listdir(directory) if f.lower().endswith(".dll") and not f.lower().endswith(".resources.dll")]):
        hint = "..\\packages\\" + f"{package_id}.{version}\\" + folder.replace("/", "\\") + "\\" + dll
        references.append((dll[:-4], hint))

sample = os.path.join(here, name)
content, compile_items = [], []
for root, directories, files in os.walk(sample):
    directories[:] = [d for d in directories if d.lower() not in ("bin", "obj")]
    for file in sorted(files):
        relative = os.path.relpath(os.path.join(root, file), sample)
        lower = file.lower()
        if lower.endswith(".csproj") or lower == "packages.config" or lower.endswith(".user"):
            continue
        (compile_items if lower.endswith(".cs") else content).append(relative)

# A stable GUID per sample (its name's bytes): the same project file each time it is written.
import hashlib
digest = hashlib.md5(name.encode("utf-8")).hexdigest().upper()
guid = f"{digest[0:8]}-{digest[8:12]}-{digest[12:16]}-{digest[16:20]}-{digest[20:32]}"

lines = [
    '<?xml version="1.0" encoding="utf-8"?>',
    '<Project ToolsVersion="15.0" DefaultTargets="Build" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">',
    '  <Import Project="$(MSBuildExtensionsPath)\\$(MSBuildToolsVersion)\\Microsoft.Common.props" Condition="Exists(\'$(MSBuildExtensionsPath)\\$(MSBuildToolsVersion)\\Microsoft.Common.props\')" />',
    '  <PropertyGroup>',
    '    <Configuration Condition=" \'$(Configuration)\' == \'\' ">Debug</Configuration>',
    '    <Platform Condition=" \'$(Platform)\' == \'\' ">AnyCPU</Platform>',
    f'    <ProjectGuid>{{{guid}}}</ProjectGuid>',
    '    <ProjectTypeGuids>{349c5851-65df-11da-9384-00065b846f21};{fae04ec0-301f-11d3-bf4b-00c04f79efbc}</ProjectTypeGuids>',
    '    <OutputType>Library</OutputType>',
    f'    <RootNamespace>{name}</RootNamespace>',
    f'    <AssemblyName>{name}</AssemblyName>',
    '    <TargetFrameworkVersion>v4.8</TargetFrameworkVersion>',
    '    <OutputPath>bin\\</OutputPath>',
    '  </PropertyGroup>',
    '  <ItemGroup>',
]
lines += [f'    <Reference Include="{assembly}" />' for assembly in dict.fromkeys(framework)]
for assembly, hint in references:
    lines += [f'    <Reference Include="{assembly}">', f'      <HintPath>{hint}</HintPath>', '    </Reference>']
lines += ['  </ItemGroup>', '  <ItemGroup>']
lines += [f'    <Content Include="{file}" />' for file in content]
for file in compile_items:
    page = file[:-3]
    if page.lower().endswith((".aspx", ".ascx", ".master", ".asax", ".ashx")):
        lines += [f'    <Compile Include="{file}">', f'      <DependentUpon>{os.path.basename(page)}</DependentUpon>', '    </Compile>']
    else:
        lines.append(f'    <Compile Include="{file}" />')
lines += ['  </ItemGroup>']
if packages:
    lines += ['  <ItemGroup>', '    <None Include="packages.config" />', '  </ItemGroup>']
lines += ['  <Import Project="$(MSBuildToolsPath)\\Microsoft.CSharp.targets" />', '</Project>', '']
with open(os.path.join(sample, name + ".csproj"), "w", encoding="utf-8", newline="\r\n") as f:
    f.write("\n".join(lines))
if packages:
    config = ['<?xml version="1.0" encoding="utf-8"?>', '<packages>']
    config += [f'  <package id="{package_id}" version="{version}" targetFramework="net48" />' for package_id, version, _, _ in packages]
    config += ['</packages>', '']
    with open(os.path.join(sample, "packages.config"), "w", encoding="utf-8", newline="\r\n") as f:
        f.write("\n".join(config))
print(f"{name}: {len(references)} references, {len(content)} content, {len(compile_items)} compiled")
for assembly, hint in references:
    print("  ", hint)
