using System;
using System.Security.Cryptography;
using System.Text;

namespace CadTranslatePlugin.Licensing
{
    /// <summary>
    /// RSA 离线授权：对授权负载签名/验签。
    /// 负载格式：产品ID | 机器码 | 到期日
    ///   - 到期日 = permanent 表示永久；否则为 yyyy-MM-dd。
    /// License 字符串格式：Base64(负载) "|" Base64(SHA256 签名)
    /// </summary>
    public static class RsaLicense
    {
        /// <summary>负载字段分隔符（与 License 的整体分隔符一致）。</summary>
        public const string Separator = "|";
        /// <summary>永久授权标识。</summary>
        public const string Permanent = "permanent";
        /// <summary>默认产品标识（销售方工具与插件保持一致）。</summary>
        public const string DefaultProduct = "CadTranslatePlugin";

        /// <summary>构造待签名负载。</summary>
        public static string BuildPayload(string product, string machine, string expiry)
        {
            var exp = string.IsNullOrWhiteSpace(expiry) ? Permanent : expiry.Trim();
            return product + Separator + machine + Separator + exp;
        }

        /// <summary>用销售方私钥对负载签名，返回 License 字符串。</summary>
        public static string Sign(string payload, string privateKeyXml)
        {
            using (var rsa = new RSACryptoServiceProvider(2048))
            {
                rsa.FromXmlString(privateKeyXml);
                var data = Encoding.UTF8.GetBytes(payload);
                var sig = rsa.SignData(data, new SHA256CryptoServiceProvider());
                return Convert.ToBase64String(Encoding.UTF8.GetBytes(payload)) + Separator + Convert.ToBase64String(sig);
            }
        }

        /// <summary>
        /// 校验 License 是否有效：①签名由对应私钥签发 ②产品匹配 ③机器码匹配 ④未过期。
        /// </summary>
        public static bool Validate(string license, string publicKeyXml,
            string expectedProduct, string expectedMachine, DateTime now)
        {
            if (string.IsNullOrWhiteSpace(license)) return false;
            var parts = license.Split(new[] { Separator }, StringSplitOptions.None);
            if (parts.Length != 2) return false;

            byte[] payloadBytes, sig;
            try
            {
                payloadBytes = Convert.FromBase64String(parts[0]);
                sig = Convert.FromBase64String(parts[1]);
            }
            catch { return false; }

            using (var rsa = new RSACryptoServiceProvider(2048))
            {
                try { rsa.FromXmlString(publicKeyXml); }
                catch { return false; }
                if (!rsa.VerifyData(payloadBytes, new SHA256CryptoServiceProvider(), sig)) return false;
            }

            var payload = Encoding.UTF8.GetString(payloadBytes);
            var fields = payload.Split(new[] { Separator }, StringSplitOptions.None);
            if (fields.Length < 3) return false;

            if (!string.Equals(fields[0], expectedProduct, StringComparison.Ordinal)) return false;
            if (!string.Equals(fields[1], expectedMachine, StringComparison.OrdinalIgnoreCase)) return false;

            var expiry = fields[2];
            if (string.Equals(expiry, Permanent, StringComparison.OrdinalIgnoreCase)) return true;
            if (DateTime.TryParse(expiry, out var exp)) return now.Date <= exp.Date;
            return false;
        }

        /// <summary>解析 License 负载字段（产品/机器码/到期日），用于销售工具显示；格式非法返回 null。</summary>
        public static string[] DecodePayload(string license)
        {
            if (string.IsNullOrWhiteSpace(license)) return null;
            var parts = license.Split(new[] { Separator }, StringSplitOptions.None);
            if (parts.Length != 2) return null;
            try
            {
                return Encoding.UTF8.GetString(Convert.FromBase64String(parts[0]))
                    .Split(new[] { Separator }, StringSplitOptions.None);
            }
            catch { return null; }
        }
    }
}
