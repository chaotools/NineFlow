# NineFlow layout preview

This isolated WPF renderer uses the actual MainWindow.xaml and Theme.xaml with sample rows. It removes code-behind event handlers, never starts the app, registers hotkeys, sends input, loads user configuration, checks updates, or installs anything. It renders the 880/760 DIP layouts with two rows and a scrolling 20-row running-state sample.

From repo root:

```powershell
dotnet run --project tools/LayoutPreview/LayoutPreview.csproj -c Release -- src/NineFlow.Wpf artifacts/layout-preview
```

The new visual hierarchy is based on the [UI template](https://github.com/freestylefly/awesome-gpt-image-2/blob/main/docs/templates.md#tpl-ui): compact Windows layout, clear emphasis, readable actual labels, constrained palette and no fabricated features. The original logo and all named controls, automation IDs, and event hooks remain intact. The preview is not a full runtime end-to-end test.
