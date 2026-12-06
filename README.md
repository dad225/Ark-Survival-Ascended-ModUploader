# Ark-Survival-Ascended-ModUploader
QQ:1907976915 
ARK 模组直传
Windows 桌面工具，使用自己的 CurseForge 账号，把已经生成的 ARK: Survival Ascended 源码 ZIP 直接提交到官方云构建。上传与失败重试均直接读取原 ZIP，不调用编辑器、不重新压缩，也不改写模组工程。
1.1 版增加“打包源码”：可直接从模组工程目录生成新的源码 ZIP，再载入上传区。
使用
1. 运行 ArkModZipUploader.exe。首次使用会从本机 DevKit 的 Projects/ShooterGame/Config/DefaultGame.ini 导入官方游戏连接配置；自动定位失败时点击“选择 DevKit 配置”。导入后可以关闭编辑器运行。程序不读取编辑器中的个人登录信息，发行包不内置 API key。
2. 使用绑定 CurseForge 账号的邮箱获取官方验证码，在工具内登录；支持 QQ、Gmail 等正常收信的邮箱。登录前展示从官方接口获取的当前条款。
3. 选择本人拥有或参与的模组项目，拖入现成的 -Source.zip。也可在工具内新建 CurseForge 项目。
4. 填写更新说明，选择 PC Only 或 Cross-Platform，选择审核通过后手动或自动发布，点击“上传现成 ZIP”。
5. 上传完成后点击“项目页面”，查看官方云构建及审核状态。手动发布保持为手动操作。
修改工程后打包
先在 DevKit 中保存要发布的修改，再点击 ZIP 区域右侧的橙色“打包源码”。选择本机模组或手动指定同时含 .uplugin 与 Content 的模组根目录，确认新的输出文件名，点击“生成源码 ZIP”。默认采用快速压缩；可改为“更小体积”。SDK 版本优先沿用已验证源码包或本机打包记录，请以实际 DevKit 版本为准。
工具按磁盘已保存文件打包，只在包内描述文件加入 SDKVersion，保留嵌套 JSON 和插件依赖。Saved、Archive 不进入新源码包，但原目录照常保留。输出不能放在模组工程自身内部，也不会覆盖已有 ZIP；默认文件名带时间。打包期间如果工程文件发生增删或修改，会停止并要求保存后重试。
打包完成后自动载入新 ZIP，不会自动上传。此前旧包未完成的上传会加密保留到历史暂停记录，避免新内容混入旧分块；可通过“上传记录 / 未完成会话”载入原包继续。
版本号按 ZIP 内 settings.cfg 中的版本加一建议填写，默认提交文件名与编辑器一致，为 模组名-Source 版本.zip。工具会单独记住成功上传的下一个版本号，不修改 ZIP。
重试与记录
按官方大小将 ZIP 切为 100 MiB 分块，通过官方分块上传服务提交。每次只流式读取当前分块，支持大于 4 GB 的文件。网络失败最多尝试三次当前分块，权限及登录错误直接显示。
已被服务器确认的分块记录在本机。重开工具后，用同一账号、同一 ZIP 和同一组选项继续；指纹、账号或选项不同会停止，避免混传。会话过期由服务端决定；过期时在“上传记录 / 未完成会话”中结束旧会话，再复用同一 ZIP 新建上传。如果最后一块的确认丢失，先查看项目页面，确认是否已成功接收。
程序资料目录为 %LOCALAPPDATA%/ArkModZipUploader。账号令牌、连接 key 和未完成会话使用 Windows 当前用户 DPAPI 加密；源码 ZIP 留在原位置。日志不记录验证码、账号令牌或 key。点击“退出账号”清除本工具保存的账号令牌。
“停止上传”会保留已确认分块。重新打开工具不会自动续传，必须再次点击上传按钮。修改后的新源码包使用新的上传会话。
VS2022 构建
安装 .NET 8 SDK / 桌面开发工作负载，用 VS2022 17.8 或更新版本打开 ArkModZipUploader.sln，或在 PowerShell 7 运行：
dotnet build .\ArkModZipUploader.sln -c Release
dotnet publish .\ArkModZipUploader.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false -o .\dist\win-x64
自包含发行版无需另装 .NET 或启动 DevKit。源代码没有第三方运行依赖。
验证
dotnet .\bin\Release\net8.0-windows\ArkModZipUploader.dll --self-test .\validation\self-tests.json
dotnet .\bin\Release\net8.0-windows\ArkModZipUploader.dll --diagnose F:\ARKDevkit .\validation\live-diagnostics.json
自测使用本地模拟服务覆盖邮箱登录请求、官方提交字段、中文更新说明、分块网络重试、跨进程恢复、ZIP 字节保持不变、DPAPI 及超过 4 GB 的偏移计算。诊断只访问官方条款、云构建版本和分类，不登录或上传项目。真实账号登录、正式源码提交和云构建验收须分别记录，不能用模拟测试代替。
打包测试另覆盖资源与依赖保留、原工程只读、取消清理、输出目录防递归、打包期间外部编辑检测以及旧会话加密归档。已经使用隔离的真实 XADL1 资产样本打包并核对资源 SHA-256 和 ZIP CRC。
命令行打包（也不需要启动编辑器）：
.\ArkModZipUploader.exe --pack-source 'F:\ARKDevkit\Projects\ShooterGame\Mods\XADL1' 'F:\ARKDevkit\ModTools\Output\XADL1-Source-new.zip' 838712
输出文件必须不存在。命令行会在 ZIP 相邻位置写入 .pack.json 结果记录。
协议依据
- 官方邮箱登录及会话说明
- 官方源码及分块上传说明
- 官方编辑器插件
- 本机 DevKit CL 838712 的只读反射及 SDK 符号核对。上传字段包含 isSourceFile=true、autoCookingType=PCOnly/All、gameVersionIds=-1、releaseType=Release 及 isMarkedForManualRelease，与该版本截图中的上传流程对应。
- 创建分块会话时使用官方 SDK 的 URL-encoded 元数据请求；传输二进制块时才使用 multipart。已实际通过服务器校验并成功传输分块，随后按用户要求停止；没有把未完成上传或云构建称为通过。
