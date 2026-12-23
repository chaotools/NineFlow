function New-NineFlowTestWorkspace([string]$SourceExe, [string]$Root) {
    if (-not (Test-Path -LiteralPath $SourceExe -PathType Leaf)) { throw "找不到 $SourceExe" }
    $instance = $null
    if ([Threading.Mutex]::TryOpenExisting('Local\NineFlow.SingleInstance.v1', [ref]$instance)) {
        $instance.Dispose()
        throw '已有九序实例，请在独立桌面会话运行测试。'
    }
    $script:ownedProcesses = [Collections.Generic.List[Diagnostics.Process]]::new()
    $dir = New-Item -ItemType Directory -Path (Join-Path $Root ([guid]::NewGuid().ToString('N'))) -Force
    Copy-Item -LiteralPath $SourceExe -Destination $dir.FullName
    return $dir.FullName
}

function Stop-NineFlowTestProcesses {
    foreach ($child in $script:ownedProcesses) {
        if (-not $child.HasExited) {
            $null = $child.CloseMainWindow()
            if (-not $child.WaitForExit(1200)) {
                if ($child.HasExited) { continue }
                $child.Kill()
                if (-not $child.WaitForExit(5000)) { throw '测试进程未退出' }
            }
        }
        $child.Dispose()
    }
    $script:ownedProcesses.Clear()
}
