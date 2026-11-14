// 内嵌资源加密（AES-256-CBC）
// 密文格式：'N','K','P','1' + 16 字节 IV + AES-CBC(PKCS7) 密文
// 密钥 = SHA256(BuildKey.Seed + "NkHub.pack.v1")，BuildKey.Seed 由
// tools\encrypt-resources.ps1 在构建时随机生成并写入 src\_BuildKey.cs。
// 注意：这是「防随手解包」不是密码学意义上的保密——密钥必须随 exe 发布，
// 有逆向能力的人仍能从内存里取到明文。
using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace NkHub
{
    internal static class PackCrypto
    {
        static readonly byte[] Magic = new byte[] { 0x4E, 0x4B, 0x50, 0x31 }; // "NKP1"
        const int IVLen = 16;
        const int HeaderLen = 4 + IVLen;

        static byte[] _key;

        static byte[] Key()
        {
            if (_key != null) return _key;
            byte[] salt = Encoding.ASCII.GetBytes("NkHub.pack.v1");
            using (var sha = SHA256.Create())
            {
                var buf = new byte[BuildKey.Seed.Length + salt.Length];
                Buffer.BlockCopy(BuildKey.Seed, 0, buf, 0, BuildKey.Seed.Length);
                Buffer.BlockCopy(salt, 0, buf, BuildKey.Seed.Length, salt.Length);
                _key = sha.ComputeHash(buf);
            }
            return _key;
        }

        internal static bool IsEncrypted(byte[] data)
        {
            if (data == null || data.Length < HeaderLen + 1) return false;
            for (int i = 0; i < Magic.Length; i++)
                if (data[i] != Magic[i]) return false;
            return true;
        }

        /// <summary>密文则解密；明文（旧包/开发构建）原样返回。</summary>
        internal static byte[] Open(byte[] data)
        {
            if (!IsEncrypted(data)) return data;
            try
            {
                using (var aes = new AesCryptoServiceProvider())
                {
                    aes.Key = Key();
                    aes.Mode = CipherMode.CBC;
                    aes.Padding = PaddingMode.PKCS7;
                    var iv = new byte[IVLen];
                    Buffer.BlockCopy(data, 4, iv, 0, IVLen);
                    aes.IV = iv;
                    using (var dec = aes.CreateDecryptor())
                    using (var ms = new MemoryStream())
                    using (var cs = new CryptoStream(ms, dec, CryptoStreamMode.Write))
                    {
                        cs.Write(data, HeaderLen, data.Length - HeaderLen);
                        cs.FlushFinalBlock();
                        return ms.ToArray();
                    }
                }
            }
            catch
            {
                // 密钥不匹配（例如用旧密钥构建的密文）：返回空，交给调用方走兜底
                return new byte[0];
            }
        }

        /// <summary>读取并解密一个内嵌资源；资源不存在返回 null。</summary>
        internal static byte[] ReadResource(string name)
        {
            try
            {
                var asm = Assembly.GetExecutingAssembly();
                using (var st = asm.GetManifestResourceStream(name))
                {
                    if (st == null) return null;
                    var buf = new byte[st.Length];
                    int off = 0;
                    while (off < buf.Length)
                    {
                        int n = st.Read(buf, off, buf.Length - off);
                        if (n <= 0) break;
                        off += n;
                    }
                    return Open(buf);
                }
            }
            catch { return null; }
        }

        /// <summary>按后缀查找内嵌资源并解密（用于资源名带命名空间前缀的情况）。</summary>
        internal static byte[] ReadResourceBySuffix(string suffix)
        {
            try
            {
                var asm = Assembly.GetExecutingAssembly();
                foreach (var rn in asm.GetManifestResourceNames())
                    if (rn.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                        return ReadResource(rn);
            }
            catch { }
            return null;
        }
    }
}
