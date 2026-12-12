# Pagurian.Sdk

`Pagurian.Sdk` is the contract package for independently developed Pagurian modules.
It provides module, shell, cell, billboard, configuration, theme, logging, asset,
and message APIs. The package version and its Microsoft.UI.Reactor dependency
must exactly match the running Pagurian host.

Reference the package without deploying its runtime assembly:

```xml
<PackageReference Include="Pagurian.Sdk" Version="[0.1.0-preview.2]">
  <ExcludeAssets>runtime</ExcludeAssets>
</PackageReference>
```

See the Pagurian repository's external-module documentation for the complete
project and bundle contract.

## Persistent cells and Reactor views

Register a persistent `ShellCell` instance with `AddCell(new MyCell(...))`.
Registration binds its `Owner` and rejects adding the same instance twice,
including after removal. The host retains the instance; Reactor owns its views.
`CreateComponent()` must return a fresh element on every call, typically
`View<MyCellView>()`, where `MyCellView : ShellCellView<MyCell>`.
Several views of one cell may exist simultaneously.

Override `GetTooltip()` (null/empty means none), `CreateBillboard()` (null means
none), and `OnClicked()` for behavior. The default click calls
`ToggleBillboard()`; protected `ShowBillboard()`, `HideBillboard()` and
`ToggleBillboard()` request host-managed placement and dismissal.
`Billboard.OwnerCell` exposes its owning cell. External assemblies override
`CreateBillboard()` with `protected override`.

Keep cell-specific state on the logical cell and call `NotifyChanged()` on the
UI thread when it changes. Call `UseCell()` unconditionally from the view's
`Render()` to subscribe to cell and theme changes, with automatic unsubscription.
Shared domain models may retain their own events; subscribe using `UseEffect`.

## Cell simple mode

A `ShellCell` may implement `IShellCellSimpleMode` to offer a narrower
presentation when taskbar capacity is scarce. Keep the boolean on the cell,
make `SetSimpleMode` idempotent, and call `NotifyChanged()` when presentation
changes so the views rerender and the host can remeasure. Cells without the
interface stay Normal. The host chooses when; the cell chooses the presentation.

A cell that can be Simple only in some states, or that wants the host to
prefer certain cells first, may also implement `IShellCellSimpleModePolicy`:
`CanUseSimpleMode = false` keeps that cell in Normal mode, while
`SimpleModePriority` orders eligible cells within their owning Shell (smaller
values first; ties keep tray order). The policy never changes Shell order,
visual cell order or overflow order.
