## v0.4.3：轻量单 EXE 正式发布

- 下载 `SerialLog-*-win-x64-lite.exe` 即可使用，无需解压，也不内置运行时。缺少运行时时按提示安装 [.NET 10 Desktop Runtime（x64）](https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0)。
- 轻量版保留串口、HEX、Ymodem、命令组和协作功能。可选的 `.sha256.txt` 用于校验下载，不是运行依赖。
- 保留自包含的签名 MSIX 及证书。新版本不再生成旧自包含便携 ZIP；历史 Release 资产保持原样。

### 升级须知

- v0.4.2 等旧便携版只能识别原来的 ZIP。旧版如果提示发布资源不完整，请打开发布页手动下载轻量 EXE，另建目录并复制原 `data` 后启动。
- 新版仍可在线检查并提示有更新，轻量 EXE 和 MSIX 均由用户从发布页手动安装。更新轻量版前先退出，再替换旧 EXE，保留完整 `data`。
