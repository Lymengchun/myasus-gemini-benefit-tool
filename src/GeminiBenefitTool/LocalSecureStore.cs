using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;

namespace GeminiBenefitTool
{
    public sealed class SavedSsoSession
    {
        public string Ticket { get; set; } = string.Empty;
        public string CusId { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public string NickName { get; set; } = string.Empty;
        public DateTimeOffset SavedAtUtc { get; set; }
    }

    public sealed class SavedMemberToken
    {
        public string Token { get; set; } = string.Empty;
        public string TicketHash { get; set; } = string.Empty;
        public DateTimeOffset ExpiresAtUtc { get; set; }
    }

    public static class LocalSecureStore
    {
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("MyASUS.GeminiBenefitTool.LocalStore.v1");

        private static string DataDir
        {
            get
            {
                string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        private static string SessionFilePath => Path.Combine(DataDir, "sso_session.dat");
        private static string MemberTokenFilePath => Path.Combine(DataDir, "member_token.dat");

        public static string ComputeShortHash(string input)
        {
            if (string.IsNullOrEmpty(input)) return string.Empty;
            using var sha = SHA256.Create();
            byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(input));
            return BitConverter.ToString(hash, 0, 8).Replace("-", "");
        }

        public static void SaveSession(SavedSsoSession session)
        {
            if (session == null) return;
            session.SavedAtUtc = DateTimeOffset.UtcNow;
            WriteProtectedJson(SessionFilePath, session);
        }

        public static SavedSsoSession LoadSession()
        {
            return ReadProtectedJson<SavedSsoSession>(SessionFilePath);
        }

        public static void ClearSession()
        {
            if (File.Exists(SessionFilePath)) File.Delete(SessionFilePath);
            ClearMemberToken();
        }

        public static DateTimeOffset? TryExtractJwtExpiryUtc(string jwt)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(jwt)) return null;
                string[] parts = jwt.Split('.');
                if (parts.Length < 2) return null;
                string b64 = parts[1].Replace('-', '+').Replace('_', '/');
                while (b64.Length % 4 != 0) b64 += "=";
                string json = Encoding.UTF8.GetString(Convert.FromBase64String(b64));
                var jo = Newtonsoft.Json.Linq.JObject.Parse(json);
                if (jo["exp"] != null && long.TryParse(jo["exp"].ToString(), out long expUnix))
                {
                    return DateTimeOffset.FromUnixTimeSeconds(expUnix);
                }
            }
            catch { }
            return null;
        }

        public static void SaveMemberToken(string token, string ticket, int fallbackTtlSeconds = 285)
        {
            if (string.IsNullOrWhiteSpace(token)) return;
            DateTimeOffset expiresUtc = DateTimeOffset.UtcNow.AddSeconds(fallbackTtlSeconds);
            DateTimeOffset? jwtExp = TryExtractJwtExpiryUtc(token);
            if (jwtExp.HasValue)
            {
                // Always obey actual server JWT exp claim with a 15-second safety margin (ASUS MemberToken TTL is 300s / 5m)
                DateTimeOffset safeJwtExp = jwtExp.Value.AddSeconds(-15);
                if (safeJwtExp < expiresUtc)
                {
                    expiresUtc = safeJwtExp;
                }
            }

            var entry = new SavedMemberToken
            {
                Token = token,
                TicketHash = ComputeShortHash(ticket),
                ExpiresAtUtc = expiresUtc
            };
            WriteProtectedJson(MemberTokenFilePath, entry);
        }

        public static SavedMemberToken LoadValidMemberToken(string currentTicket)
        {
            var entry = ReadProtectedJson<SavedMemberToken>(MemberTokenFilePath);
            if (entry == null || string.IsNullOrWhiteSpace(entry.Token))
                return null;

            // Double-check real JWT exp claim on load so an expired token is never mistakenly sent
            DateTimeOffset? jwtExp = TryExtractJwtExpiryUtc(entry.Token);
            if (jwtExp.HasValue && jwtExp.Value.AddSeconds(-10) <= DateTimeOffset.UtcNow)
            {
                ClearMemberToken();
                return null;
            }

            if (entry.ExpiresAtUtc <= DateTimeOffset.UtcNow)
                return null;

            if (!string.IsNullOrEmpty(currentTicket) &&
                !string.Equals(entry.TicketHash, ComputeShortHash(currentTicket), StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return entry;
        }

        public static void ClearMemberToken()
        {
            if (File.Exists(MemberTokenFilePath)) File.Delete(MemberTokenFilePath);
        }

        private static void WriteProtectedJson<T>(string path, T obj)
        {
            string json = JsonConvert.SerializeObject(obj);
            byte[] plain = Encoding.UTF8.GetBytes(json);
            byte[] cipher = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(path, cipher);
        }

        private static T ReadProtectedJson<T>(string path) where T : class
        {
            try
            {
                if (!File.Exists(path)) return null;
                byte[] cipher = File.ReadAllBytes(path);
                byte[] plain = ProtectedData.Unprotect(cipher, Entropy, DataProtectionScope.CurrentUser);
                string json = Encoding.UTF8.GetString(plain);
                return JsonConvert.DeserializeObject<T>(json);
            }
            catch
            {
                return null;
            }
        }
    }
}
