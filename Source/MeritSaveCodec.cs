using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace MeritMod.Core
{
    /// <summary>
    /// 内嵌存档载荷的编解码：把整条序列化字节流切成若干片、每片 Base64 成一个字符串。
    ///
    /// 背景（反编译 TaleWorlds.SaveSystem 钉死）：
    ///   · ArchiveSerializer.SerializeEntry      长度用 WriteShort((short)entry.Data.Length)
    ///   · ContainerSaveData.WriteElementEntry   单元素长度用 WriteShort((short)data.GetDataSize())
    ///   · SaveContext.stringWriter              单字符串长度用 WriteShort((short)stringSizeInBytes)
    ///   三者上限都是 short.MaxValue = 32767 字节，容器整体大小走 WriteInt 不受限。
    ///
    /// 旧做法「一个老兵序列化成一条字符串、作为一个 List 元素」会让单个老兵记录（履历无上限增长）
    /// 直接对着 32767 字节，撞破即 short 溢出 → 存档长度字段损坏 → 读档错位/坏档。
    /// 现在改为「整条流切片」：单个记录无论多长都只是流里的字节，单元素恒为 28000 字符，悬崖消失。
    /// </summary>
    internal static class MeritSaveCodec
    {
        /// <summary>每片承载的原始字节数。取 21000（3 的倍数）→ Base64 后 28000 字符，
        /// 距 32767 上限留出约 4.7KB 余量，且远小于任何原生长度字段限制。</summary>
        public const int ChunkBytes = 21000;

        /// <summary>把整条字节流切成 Base64 片（片序即数组序，读回时按序拼接）</summary>
        public static List<string> SplitToChunks(byte[] bytes)
        {
            var chunks = new List<string>();
            if (bytes == null || bytes.Length == 0) return chunks;
            for (int offset = 0; offset < bytes.Length; offset += ChunkBytes)
            {
                int len = Math.Min(ChunkBytes, bytes.Length - offset);
                chunks.Add(Convert.ToBase64String(bytes, offset, len));
            }
            return chunks;
        }

        /// <summary>把 Base64 片按序拼回整条字节流；任一片为空或解码失败返回 null（调用方据此回退）</summary>
        public static byte[] JoinFromChunks(List<string> chunks)
        {
            if (chunks == null || chunks.Count == 0) return null;
            try
            {
                var parts = new List<byte[]>(chunks.Count);
                int total = 0;
                for (int i = 0; i < chunks.Count; i++)
                {
                    string c = chunks[i];
                    if (string.IsNullOrEmpty(c)) return null;
                    byte[] p = Convert.FromBase64String(c);
                    parts.Add(p);
                    total += p.Length;
                }
                var all = new byte[total];
                int pos = 0;
                for (int i = 0; i < parts.Count; i++)
                {
                    Buffer.BlockCopy(parts[i], 0, all, pos, parts[i].Length);
                    pos += parts[i].Length;
                }
                return all;
            }
            catch { return null; }
        }

        /// <summary>内容 SHA1（小写十六进制）。读档时校验分片拼接完整性，不匹配即回退外部备份。
        /// 用固定算法名而非 SHA1.Create()，避免个别运行环境拿不到实现。</summary>
        public static string ComputeSha1(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return string.Empty;
            try
            {
                using (var sha = new SHA1CryptoServiceProvider())
                {
                    byte[] h = sha.ComputeHash(bytes);
                    var sb = new StringBuilder(h.Length * 2);
                    for (int i = 0; i < h.Length; i++) sb.Append(h[i].ToString("x2"));
                    return sb.ToString();
                }
            }
            catch { return string.Empty; }
        }

        /// <summary>文本 → UTF8 字节流（空文本返回空数组而不是 null）</summary>
        public static byte[] ToBytes(string text)
        {
            return string.IsNullOrEmpty(text) ? new byte[0] : Encoding.UTF8.GetBytes(text);
        }

        /// <summary>UTF8 字节流 → 文本（空流返回 null）</summary>
        public static string ToText(byte[] bytes)
        {
            return bytes == null || bytes.Length == 0 ? null : Encoding.UTF8.GetString(bytes);
        }
    }
}
