#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace AIFramework.Boot.AOT
{
    /// <summary>
    /// 内置在 AOT 母包中的受信任发布者 RSA 公钥（支持多密钥并行以平滑轮换与吊销旧密钥）。
    /// </summary>
    [Serializable]
    public sealed class HotUpdateTrustedKey
    {
        public string keyId = string.Empty;
        public string modulusBase64 = string.Empty;
        public string exponentBase64 = string.Empty;

        public HotUpdateTrustedKey()
        {
        }

        public HotUpdateTrustedKey(string keyId, string modulusBase64, string exponentBase64)
        {
            this.keyId = keyId ?? string.Empty;
            this.modulusBase64 = modulusBase64 ?? string.Empty;
            this.exponentBase64 = exponentBase64 ?? string.Empty;
        }
    }

    /// <summary>
    /// 发布构建侧使用的 RSA 签名密钥对（私钥绝不得打入客户端母包或热更包）。
    /// </summary>
    public sealed class HotUpdateSigningKeyPair
    {
        public HotUpdateSigningKeyPair(string keyId, RSAParameters parameters)
        {
            if (string.IsNullOrWhiteSpace(keyId))
            {
                throw new ArgumentException("签名密钥 ID 不能为空。", nameof(keyId));
            }

            if (parameters.Modulus == null || parameters.Exponent == null || parameters.D == null)
            {
                throw new ArgumentException("签名密钥对缺少完整 RSA 私钥参数。", nameof(parameters));
            }

            KeyId = keyId.Trim();
            Parameters = parameters;
        }

        public string KeyId { get; }
        public RSAParameters Parameters { get; }

        public HotUpdateTrustedKey ExportPublicKey()
        {
            return new HotUpdateTrustedKey(
                KeyId,
                Convert.ToBase64String(Parameters.Modulus!),
                Convert.ToBase64String(Parameters.Exponent!));
        }

        public static HotUpdateSigningKeyPair Generate(string keyId, int keySizeBits = 2048)
        {
            if (keySizeBits < 2048)
            {
                throw new ArgumentOutOfRangeException(nameof(keySizeBits), "商业签名密钥长度不得低于 2048 位。");
            }

            // Unity 6 编辑器 Mono 运行时中 RSA.Create(int) 会忽略位宽回落到 1024 位；
            // 使用 RSACryptoServiceProvider(keySizeBits) 并在导出后强校验模数长度，确保全运行时严格达到目标强度。
            using (var rsa = new RSACryptoServiceProvider(keySizeBits))
            {
                rsa.PersistKeyInCsp = false;
                RSAParameters parameters = rsa.ExportParameters(includePrivateParameters: true);
                int actualBits = (parameters.Modulus?.Length ?? 0) * 8;
                if (actualBits < keySizeBits)
                {
                    throw new InvalidOperationException(
                        "RSA 密钥生成强度不足：期望 >= " + keySizeBits + " 位，实际 " + actualBits + " 位。");
                }

                return new HotUpdateSigningKeyPair(keyId, parameters);
            }
        }

        public string ToJson()
        {
            var sb = new StringBuilder(2048);
            sb.Append("{\n");
            sb.Append("  \"keyId\": \"").Append(EscapeJson(KeyId)).Append("\",\n");
            sb.Append("  \"modulusBase64\": \"").Append(Convert.ToBase64String(Parameters.Modulus!)).Append("\",\n");
            sb.Append("  \"exponentBase64\": \"").Append(Convert.ToBase64String(Parameters.Exponent!)).Append("\",\n");
            sb.Append("  \"dBase64\": \"").Append(Convert.ToBase64String(Parameters.D!)).Append("\",\n");
            sb.Append("  \"pBase64\": \"").Append(Convert.ToBase64String(Parameters.P!)).Append("\",\n");
            sb.Append("  \"qBase64\": \"").Append(Convert.ToBase64String(Parameters.Q!)).Append("\",\n");
            sb.Append("  \"dpBase64\": \"").Append(Convert.ToBase64String(Parameters.DP!)).Append("\",\n");
            sb.Append("  \"dqBase64\": \"").Append(Convert.ToBase64String(Parameters.DQ!)).Append("\",\n");
            sb.Append("  \"inverseQBase64\": \"").Append(Convert.ToBase64String(Parameters.InverseQ!)).Append("\"\n");
            sb.Append("}\n");
            return sb.ToString();
        }

        public static HotUpdateSigningKeyPair FromJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                throw new InvalidDataException("签名密钥 JSON 为空。");
            }

            Dictionary<string, string> fields = HotUpdateSignature.ParseFlatStringObject(json, "签名密钥");
            string keyId = ReadRequiredField(fields, "keyId", "签名密钥");
            var rsaParams = new RSAParameters
            {
                Modulus = DecodeBase64Field(fields, "modulusBase64", "签名密钥"),
                Exponent = DecodeBase64Field(fields, "exponentBase64", "签名密钥"),
                D = DecodeBase64Field(fields, "dBase64", "签名密钥"),
                P = DecodeBase64Field(fields, "pBase64", "签名密钥"),
                Q = DecodeBase64Field(fields, "qBase64", "签名密钥"),
                DP = DecodeBase64Field(fields, "dpBase64", "签名密钥"),
                DQ = DecodeBase64Field(fields, "dqBase64", "签名密钥"),
                InverseQ = DecodeBase64Field(fields, "inverseQBase64", "签名密钥")
            };
            return new HotUpdateSigningKeyPair(keyId, rsaParams);
        }

        private static string ReadRequiredField(Dictionary<string, string> fields, string name, string label)
        {
            if (!fields.TryGetValue(name, out string? value) || string.IsNullOrWhiteSpace(value))
            {
                throw new InvalidDataException(label + "缺少字段：" + name);
            }

            return value.Trim();
        }

        private static byte[] DecodeBase64Field(Dictionary<string, string> fields, string name, string label)
        {
            string encoded = ReadRequiredField(fields, name, label);
            try
            {
                byte[] bytes = Convert.FromBase64String(encoded);
                if (bytes.Length == 0)
                {
                    throw new InvalidDataException(label + "字段为空：" + name);
                }

                return bytes;
            }
            catch (FormatException ex)
            {
                throw new InvalidDataException(label + "字段 Base64 非法：" + name, ex);
            }
        }

        private static string EscapeJson(string s)
        {
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"");
        }
    }

    /// <summary>
    /// 热更清单发布者数字签名（RSA-SHA256 PKCS#1 v1.5，独立于传输层 TLS/CDN 的 AOT 信任根）：
    /// 在注入任何 AOT 元数据与加载热更 DLL 之前，验证 <c>hotupdate-manifest.json</c> 原文字节由受信任私钥签发。
    /// </summary>
    public static class HotUpdateSignature
    {
        public const string SignatureFileName = "hotupdate-signature.json";
        public const string AlgorithmName = "RSA-SHA256";
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        /// <summary>使用发布者私钥对清单原文字节签名，生成 <c>hotupdate-signature.json</c> JSON 文本。</summary>
        public static string SignManifestBytes(byte[] manifestBytes, HotUpdateSigningKeyPair keyPair)
        {
            if (manifestBytes == null || manifestBytes.Length == 0)
            {
                throw new ArgumentException("待签名清单字节不能为空。", nameof(manifestBytes));
            }

            if (keyPair == null)
            {
                throw new ArgumentNullException(nameof(keyPair));
            }

            byte[] signature;
            using (RSA rsa = RSA.Create())
            {
                rsa.ImportParameters(keyPair.Parameters);
                signature = rsa.SignData(manifestBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            }

            var sb = new StringBuilder(512);
            sb.Append("{\n");
            sb.Append("  \"algorithm\": \"").Append(AlgorithmName).Append("\",\n");
            sb.Append("  \"keyId\": \"").Append(keyPair.KeyId.Replace("\\", "\\\\").Replace("\"", "\\\"")).Append("\",\n");
            sb.Append("  \"signatureBase64\": \"").Append(Convert.ToBase64String(signature)).Append("\"\n");
            sb.Append("}\n");
            return sb.ToString();
        }

        /// <summary>对目录中的 <c>hotupdate-manifest.json</c> 生成并写出伴随签名文件 <c>hotupdate-signature.json</c>。</summary>
        public static string WriteSignatureFile(string bundleDirectory, HotUpdateSigningKeyPair keyPair)
        {
            if (string.IsNullOrWhiteSpace(bundleDirectory))
            {
                throw new ArgumentException("热更包目录不能为空。", nameof(bundleDirectory));
            }

            string manifestPath = Path.Combine(bundleDirectory, HotUpdatePackage.ManifestFileName);
            if (!File.Exists(manifestPath))
            {
                throw new FileNotFoundException("找不到待签名热更清单：" + manifestPath, manifestPath);
            }

            byte[] manifestBytes = File.ReadAllBytes(manifestPath);
            string sigJson = SignManifestBytes(manifestBytes, keyPair);
            string sigPath = Path.Combine(bundleDirectory, SignatureFileName);
            File.WriteAllText(sigPath, sigJson, Utf8NoBom);
            return sigPath;
        }

        /// <summary>
        /// 使用母包内置受信任公钥列表校验热更清单签名（fail-closed）：
        /// 公钥表为空、签名文件非法、算法不匹配、密钥未受信任/已吊销、或签名验签失败一律抛出 <see cref="InvalidDataException"/>。
        /// </summary>
        public static string VerifyManifestBytes(
            byte[] manifestBytes,
            byte[] signatureBytes,
            IReadOnlyList<HotUpdateTrustedKey>? trustedKeys)
        {
            if (manifestBytes == null || manifestBytes.Length == 0)
            {
                throw new InvalidDataException("热更清单字节为空，无法验证发布者签名。");
            }

            if (signatureBytes == null || signatureBytes.Length == 0)
            {
                throw new InvalidDataException("缺少热更清单发布者签名文件：" + SignatureFileName);
            }

            if (trustedKeys == null || trustedKeys.Count == 0)
            {
                throw new InvalidDataException("母包未配置任何受信任发布者公钥，fail-closed 拒绝加载热更补丁。");
            }

            string sigJson = Utf8NoBom.GetString(signatureBytes);
            Dictionary<string, string> fields = ParseFlatStringObject(sigJson, "热更签名文件");
            if (!fields.TryGetValue("algorithm", out string? algorithm)
                || !string.Equals(algorithm, AlgorithmName, StringComparison.Ordinal))
            {
                throw new InvalidDataException("不支持的热更签名算法：" + (algorithm ?? "<null>"));
            }

            if (!fields.TryGetValue("keyId", out string? keyId) || string.IsNullOrWhiteSpace(keyId))
            {
                throw new InvalidDataException("热更签名文件缺少 keyId。");
            }

            if (!fields.TryGetValue("signatureBase64", out string? sigB64) || string.IsNullOrWhiteSpace(sigB64))
            {
                throw new InvalidDataException("热更签名文件缺少 signatureBase64。");
            }

            HotUpdateTrustedKey? matchedKey = null;
            for (int i = 0; i < trustedKeys.Count; i++)
            {
                HotUpdateTrustedKey? candidate = trustedKeys[i];
                if (candidate != null && string.Equals(candidate.keyId?.Trim(), keyId.Trim(), StringComparison.Ordinal))
                {
                    matchedKey = candidate;
                    break;
                }
            }

            if (matchedKey == null)
            {
                throw new InvalidDataException("热更清单签名的密钥未在母包信任列表中（或已吊销）：" + keyId);
            }

            byte[] rawSignature;
            RSAParameters publicParams;
            try
            {
                rawSignature = Convert.FromBase64String(sigB64.Trim());
                publicParams = new RSAParameters
                {
                    Modulus = Convert.FromBase64String((matchedKey.modulusBase64 ?? string.Empty).Trim()),
                    Exponent = Convert.FromBase64String((matchedKey.exponentBase64 ?? string.Empty).Trim())
                };
            }
            catch (FormatException ex)
            {
                throw new InvalidDataException("热更签名或公钥 Base64 格式非法。", ex);
            }

            if (publicParams.Modulus == null || publicParams.Modulus.Length < 256 || publicParams.Exponent == null || publicParams.Exponent.Length == 0)
            {
                throw new InvalidDataException("受信任发布者公钥参数非法或强度不足 2048 位：" + matchedKey.keyId);
            }

            using (RSA rsa = RSA.Create())
            {
                rsa.ImportParameters(publicParams);
                if (!rsa.VerifyData(manifestBytes, rawSignature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                {
                    throw new InvalidDataException("热更清单发布者签名校验失败（清单可能被篡改或伪造）。");
                }
            }

            return (matchedKey.keyId ?? string.Empty).Trim();
        }

        internal static Dictionary<string, string> ParseFlatStringObject(string json, string label)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            int i = 0;
            SkipWs(json, ref i);
            if (i >= json.Length || json[i] != '{')
            {
                throw new InvalidDataException(label + "必须是 JSON 对象。");
            }

            i++;
            SkipWs(json, ref i);
            if (i < json.Length && json[i] == '}')
            {
                return result;
            }

            while (i < json.Length)
            {
                SkipWs(json, ref i);
                string key = ReadJsonString(json, ref i, label);
                SkipWs(json, ref i);
                if (i >= json.Length || json[i] != ':')
                {
                    throw new InvalidDataException(label + "缺少冒号：" + key);
                }

                i++;
                SkipWs(json, ref i);
                string val = ReadJsonString(json, ref i, label);
                result[key] = val;
                SkipWs(json, ref i);
                if (i < json.Length && json[i] == ',')
                {
                    i++;
                    continue;
                }

                if (i < json.Length && json[i] == '}')
                {
                    i++;
                    SkipWs(json, ref i);
                    if (i != json.Length)
                    {
                        throw new InvalidDataException(label + "尾部存在多余字符。");
                    }

                    return result;
                }

                throw new InvalidDataException(label + "格式错误。");
            }

            throw new InvalidDataException(label + "未正常闭合。");
        }

        private static void SkipWs(string s, ref int i)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i]))
            {
                i++;
            }
        }

        private static string ReadJsonString(string s, ref int i, string label)
        {
            if (i >= s.Length || s[i] != '"')
            {
                throw new InvalidDataException(label + "期望字符串字面量。");
            }

            i++;
            var sb = new StringBuilder();
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"')
                {
                    return sb.ToString();
                }

                if (c == '\\')
                {
                    if (i >= s.Length)
                    {
                        throw new InvalidDataException(label + "转义字符未闭合。");
                    }

                    char esc = s[i++];
                    switch (esc)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        default:
                            throw new InvalidDataException(label + "包含不支持的转义符：\\" + esc);
                    }
                }
                else
                {
                    sb.Append(c);
                }
            }

            throw new InvalidDataException(label + "字符串未闭合。");
        }
    }
}
