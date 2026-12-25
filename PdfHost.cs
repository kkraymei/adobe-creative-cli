using System;
using System.Runtime.InteropServices;

// PDF 文档对象的类型：Windows 是 Acrobat 的 AcroExch.PDDoc（COM）。macOS 用 Mac\PdfHost.cs，成员必须一致。
partial class Adobe {
    const string PdfEngine="Acrobat";
    static Type PdfDocType(){return Type.GetTypeFromProgID("AcroExch.PDDoc");}
    static void PdfRelease(object o){Marshal.FinalReleaseComObject(o);}
}
