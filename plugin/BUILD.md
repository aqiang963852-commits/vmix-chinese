# 插件源码

本目录是 vMix 数据源插件的源码，编译产物是 `pack/vmix/datasources/ZhUiDataSource.dll`。
登记工具（`pack/vmix/bin/vmixzh-conf.exe`）的源码在 [../tools/vmixzh-conf/](../tools/vmixzh-conf/)。

## 编译

需要 vMix 自带的 `DataSourceAPI.dll`（在 vMix 安装目录里，约 15 KB）和 .NET Framework 4 的 `csc`（C# 5 语法上限）：

```
csc /target:library /platform:anycpu /r:DataSourceAPI.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Data.dll /r:System.Core.dll ZhUiDataSource.cs
csc /nologo /target:exe /platform:anycpu /optimize+ /out:vmixzh-conf.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll ..\tools\vmixzh-conf\VmixZhConf.cs
```

配置工具少了 `/optimize+` 会得到 15,360 字节，与发布的 14,848 对不上。

中文词表（`pack/vmix/languages/*.txt`）不编进 dll，运行时从 vMix 目录读取。

## 两点说明

- 编译是非确定性的（.NET 会写入时间戳），同一份源码两次编译字节不同，属正常。
- 已发布的 dll 由这份源码编译。之后只清理过源码注释，行为没有变化。
