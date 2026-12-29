# 第三方组件与分发说明

Lightroom 的工具定义来自 [Automaat/lightroom-mcp v0.30.0](https://github.com/Automaat/lightroom-mcp/tree/v0.30.0)。安装脚本从用户本机插件提取操作表并复制部分 Lua 模块，生成独立入口和日志代码。原始模块版权归 Marcin Skalski 所有，见 [MIT 许可原文](licenses/lightroom-mcp-MIT.txt)。分发生成的插件时保留 LICENSE-lightroom-mcp.txt。

UXP 加载器使用 @adobe-fixed-uxp/uxp-devtools-cli 1.6.7，见 [Apache 2.0](licenses/uxp-devtools-cli-Apache-2.0.txt)。安装依赖时使用锁文件。若附带工具，请另行核对其依赖和 NOTICE。Adobe 宿主由用户自行安装。
