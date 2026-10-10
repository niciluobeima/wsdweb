using System;
using System.Text;

namespace WsdWeb.Utilities
{
    /// <summary>
    /// CSV 导出相关的小工具。
    ///
    /// 编码选择：现场机是中文 Windows，运维常用 Excel/WPS「双击打开」CSV。
    /// 双击打开时 Excel 优先按系统 ANSI 代码页（中文机 = GBK/936）解析，
    /// 而不是去看文件是否带 UTF-8 BOM——所以直接用 GBK 输出，
    /// 双击就能正常显示中文表头与时间列，无需任何导入操作。
    ///
    /// 注意 .NET 的一个坑：new UTF8Encoding(true).GetBytes(text) 出来的字节
    /// 里根本没有 BOM（BOM 只在 StreamWriter / GetPreamble 时才会写），
    /// 所以用 UTF-8 时必须显式把 GetPreamble() 拼到正文前面。
    /// GBK 是 ANSI 代码页，不需要 BOM，Excel 按 936 直接解。
    /// </summary>
    public static class CsvHelper
    {
        /// <summary>GBK 编码（代码页 936）。.NET Framework 自带，无需注册 CodePagesEncodingProvider。</summary>
        private static readonly Encoding Gbk = Encoding.GetEncoding(936);

        /// <summary>
        /// 把文本转成「GBK」字节数组，交给 File() 返回给浏览器下载。
        /// 中文 Excel/WPS 双击打开直接正常，无需任何导入操作。
        /// </summary>
        public static byte[] ToGbk(string text)
        {
            if (text == null) text = string.Empty;
            return Gbk.GetBytes(text);
        }

        /// <summary>
        /// 把文本转成「UTF-8 + BOM」的字节数组（保留，供对编码敏感的第三方工具使用）。
        /// </summary>
        public static byte[] ToUtf8WithBom(string text)
        {
            if (text == null) text = string.Empty;

            var body = new UTF8Encoding(false).GetBytes(text);
            var bom = new UTF8Encoding(true).GetPreamble();

            var result = new byte[bom.Length + body.Length];
            Buffer.BlockCopy(bom, 0, result, 0, bom.Length);
            Buffer.BlockCopy(body, 0, result, bom.Length, body.Length);
            return result;
        }
    }
}
