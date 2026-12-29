using System;
using System.Collections.Generic;
using System.IO;

// macOS 上还没有弹窗检测：需要辅助功能权限，也要对照真实软件确定弹窗的样子。
// 在此之前宿主有弹窗时，命令会等到超时才报错，不会提前指出原因。接口与 Lightroom\HostDialog.cs 相同。
internal sealed class HostDialogException:IOException {
    public readonly bool Delivered;public readonly List<object> Dialogs;
    public HostDialogException(string message,bool delivered,List<object> dialogs):base(message){Delivered=delivered;Dialogs=dialogs;}
}
internal sealed class HostDialog {
    public HostDialog(string process,string name,string folder){}
    public void Gate(){}
    public void Watch(long nowMs,bool waitForStill,bool delivered){}
    public void AtTimeout(bool delivered){}
}
