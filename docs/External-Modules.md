# External Pagurian modules

Pagurian loads every module from a self-contained folder. The folder and
entry assembly names must match, and the module must ship its `.deps.json`:

```text
modules/
  Example.Module/
    Example.Module.dll
    Example.Module.deps.json
    Some.Private.Dependency.dll
    Assets/
```

The host supports modules beside `Pagurian.exe` and under
`%LOCALAPPDATA%\Pagurian\modules`. Loose DLLs directly under either modules
directory are ignored.

## Project contract

External modules target the same runtime and Reactor version as the host:

```xml
<PropertyGroup>
  <TargetFramework>net10.0-windows10.0.22621.0</TargetFramework>
  <UseWinUI>true</UseWinUI>
  <EnableDynamicLoading>true</EnableDynamicLoading>
  <EnableMsixTooling>false</EnableMsixTooling>
  <AppxGeneratePriEnabled>false</AppxGeneratePriEnabled>
  <IncludeProjectPriFile>false</IncludeProjectPriFile>
  <Platforms>x64</Platforms>
</PropertyGroup>

<ItemGroup>
  <PackageReference Include="Pagurian.Sdk" Version="[0.1.0-preview.3]">
    <ExcludeAssets>runtime</ExcludeAssets>
  </PackageReference>
  <PackageReference Include="Microsoft.UI.Reactor" Version="0.1.0-preview.12">
    <ExcludeAssets>runtime</ExcludeAssets>
  </PackageReference>
</ItemGroup>
```

`ExcludeAssets="runtime"` is required: the host owns the SDK and UI contract
assemblies. Do not put Pagurian.Sdk, Reactor, WinUI, Windows App SDK, WebView2
projection, or WinRT contract DLLs into a module folder.

Ship the module entry DLL, its `.deps.json`, private managed/native
dependencies, satellite resources, and assets. Each module runs in its own
non-collectible load context, so different modules may carry different
versions of the same private dependency. Framework and Pagurian UI contracts
remain shared with the host.

The loader requires exact Pagurian.Sdk and Microsoft.UI.Reactor package
versions. Incompatible bundles are rejected and reported in
`%LOCALAPPDATA%\Pagurian\pagurian-YYYY-MM-DD.log` (one file per day).

Run `tests\Verify-ModuleIsolation.ps1` to build two fixture modules carrying
different versions of the same private assembly and verify that both versions
operate in one Pagurian process.

## Cell instances and views

`Shell.AddCell(new MyCell(...))` registers a persistent `ShellFace`, binding its
`Owner` once. Override `CreateComponent()` to return a fresh Reactor element,
usually `View<MyCellView>()`, with a `ShellFaceView<MyCell>` view. The host may
render several views of the same cell at once; keep per-cell state on the
logical cell rather than component fields.

Cell behavior is overridable: `GetTooltip()`, `CreateBillboard()` and
`OnClicked()` (defaults to `ToggleBillboard()`). Protected Show/Hide/Toggle
billboard helpers use host placement, including clicks inside overflow.
Use `protected override` for `CreateBillboard()` in an external assembly.
`Billboard.OwnerCell.Owner` navigates back to the Shell.

Call `NotifyChanged()` on the UI thread for cell-state updates. Views call
`UseCell()` in `Render()` to subscribe to cell and theme changes; domain-model
subscriptions still use `UseEffect`. SDK preview.2 removes the former
`ShellFaceProps`, `ShellFaceHandle` and delegate-based `AddCell` API. Rebuild
preview.1 modules against the new contract. All external modules must match the
current preview.3 host exactly, including modules already built for preview.2.

SDK preview.3 adds host-managed region tooltips: tag `TextBlock`/`Border`
elements with `.CellTooltip(text)`; other native controls may set
`CellTooltip.TextProperty` through `.Set(...)`. Null/empty region text uses the
cell's `GetTooltip()` fallback. Pass null explicitly when a retained element
stops being a region. The host polls hit targets and opens one native WinUI
`ToolTip` (initial ~400 ms dwell, immediate switching once open). Do not use
`.ToolTip()` inside cells; ordinary billboard/configuration tooltips are unchanged.

## Optional cell simple mode

To support Pagurian's capacity-aware tray, implement
`Pagurian.Sdk.IShellFaceSimpleMode` on the `ShellFace` instance passed to `AddCell`.
Simple mode is a module-owned, narrower presentation of the same cell. Keep
the mode in cell state, make `SetSimpleMode(bool)` idempotent, and call
`NotifyChanged()` when it changes. Do not implement it on the Reactor view.
Cells without the interface remain Normal and can still
participate in the host's overflow tray.

Cells that can be Simple only in some states, or that want eligible cells
compacted in a cell-defined order, may additionally implement
`Pagurian.Sdk.IShellFaceSimpleModePolicy`. `CanUseSimpleMode = false` keeps a
cell Normal (including in overflow planning), and `SimpleModePriority` orders
eligible cells inside their owning Shell — smaller values first, ties keep tray
order. The host drops a stale Simple request if eligibility changed, then asks
the cell back to Normal on the next plan. The policy never changes Shell order,
visual cell order or overflow order.

## Local SDK package

In-repository modules reference `Pagurian.Sdk\Pagurian.Sdk.csproj` directly
and import `Pagurian.Sdk\buildTransitive\Pagurian.Sdk.props`. For a module kept
in a standalone repository, pin Pagurian as a Git submodule and generate a
local feed:

```powershell
git submodule update --init --recursive
dotnet pack vendor\Pagurian\Pagurian.Sdk\Pagurian.Sdk.csproj `
  -c Release -p:Platform=x64 -o .vs\artifacts\nuget
```

Reference `.vs\artifacts\nuget` from `NuGet.Config`, restore the external module,
then deploy its folder bundle under one of the supported modules directories.
A module is trusted in-process code; dependency isolation is not a security or
crash boundary.
