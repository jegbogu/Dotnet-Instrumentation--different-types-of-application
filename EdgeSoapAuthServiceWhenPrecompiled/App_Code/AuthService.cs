using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Web;
using System.Web.Script.Serialization;
using System.Web.Services;

namespace EdgeSoapAuthService
{
    [WebService(Namespace = "http://edgedotnetapp/authservice")]
    [WebServiceBinding(ConformsTo = WsiProfiles.BasicProfile1_1)]
    public class AuthService : WebService
    {
        private readonly string _conn;
        private readonly string _credentialsFile;      // as configured (can be ~/App_Data/..)
        private readonly string _credentialsFilePath;  // absolute path resolved at runtime
        private readonly string _secretKey;
        private readonly JavaScriptSerializer _serializer = new JavaScriptSerializer();
        private readonly ErrorCollector _errorCollector = new ErrorCollector();

        public AuthService()
        {
            _conn = System.Configuration.ConfigurationManager
                        .ConnectionStrings["EDGE_DB"].ConnectionString;

            _credentialsFile = System.Configuration.ConfigurationManager
                                   .AppSettings["CredentialsFile"]
                               ?? "~/App_Data/initialCredentials.json";

            _credentialsFilePath = ResolvePath(_credentialsFile)
                                   ?? HttpContext.Current.Server.MapPath("~/App_Data/initialCredentials.json");

            // ensure App_Data exists (and telemetry log path works)
            var dir = Path.GetDirectoryName(_credentialsFilePath);
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);

            _secretKey = System.Configuration.ConfigurationManager
                             .AppSettings["SecretKey"]
                         ?? "ReplaceWithASecretKey_ChangeIt";
        }

        // ---- simple file logger into App_Data/telemetry.log ----
        private void Log(string msg)
        {
            try
            {
                var p = HttpContext.Current.Server.MapPath("~/App_Data/telemetry.log");
                File.AppendAllText(p, $"[{DateTime.UtcNow:O}] {msg}\r\n");
            }
            catch { /* ignore log failures */ }
        }

        [WebMethod(Description = "Simple backend health check.")]
        public string TestBackend()
        {
            return _serializer.Serialize(new { message = "Successful backend test fast" });
        }

        [WebMethod(Description = "Register a new user (SOAP).")]
        public string Register(string email, string username)
        {
            var ctx = HttpContext.Current;

            try
            {
                Log($"REGISTER start email='{email}' user='{username}'");

                // --- validation (400) ---
                if (string.IsNullOrWhiteSpace(email) || email.Length < 8 ||
                    !Regex.IsMatch(email, @"^[^\s@]+@[^\s@]+\.[^\s@]+$"))
                {
                    Log("REGISTER fail: invalid email");
                    return Fail(400, "Validation failed: invalid email");
                }
                if (string.IsNullOrWhiteSpace(username) || username.Length < 3)
                {
                    Log("REGISTER fail: username too short");
                    return Fail(400, "Validation failed: username too short");
                }

                // --- generate password (same logic you had) ---
                var rnd = new Random();
                char[] special = "#!@$%^&*()_-+=?.></:;~".ToCharArray();
                char[] apl = "abcdefghijklmnopqrstuvwxyz".ToCharArray();
                Func<char[], int, string> RandChars = (arr, count) =>
                    new string(Enumerable.Range(0, count).Select(_ => arr[rnd.Next(arr.Length)]).ToArray());

                var firstRand = RandChars(special, 6);
                var secondRand = RandChars(special, 6);
                var firstapp = RandChars(apl, 2) + char.ToUpper(RandChars(apl, 1)[0]) + char.ToUpper(RandChars(apl, 1)[0]);
                var randomNum = rnd.Next(0, 9999).ToString();
                var emailPa = email.Length >= 2 ? email.Substring(0, 2).ToUpper() : email.ToUpper();
                var password = $"{firstRand}{randomNum}{emailPa}{firstapp}{secondRand}";
                Log("REGISTER generated password");

                // --- write to credentials file (500 if fails) ---
                try
                {
                    var userCredentials = new Dictionary<string, string>
                    {
                        { "username", username }, { "password", password }, { "email", email }
                    };

                    List<Dictionary<string, string>> fileContent = new List<Dictionary<string, string>>();
                    if (File.Exists(_credentialsFilePath))
                    {
                        var raw = File.ReadAllText(_credentialsFilePath);
                        if (!string.IsNullOrWhiteSpace(raw))
                        {
                            fileContent = _serializer
                                .Deserialize<List<Dictionary<string, string>>>(raw)
                                ?? new List<Dictionary<string, string>>();
                        }
                    }
                    fileContent.Add(userCredentials);
                    File.WriteAllText(_credentialsFilePath, _serializer.Serialize(fileContent));
                    Log("REGISTER wrote credentials file");
                }
                catch (Exception exFile)
                {
                    Log("REGISTER file write FAILED: " + exFile.Message);
                    return Fail(500, "Error writing to file", exFile);
                }

                // --- hash password ---
                string salt = Guid.NewGuid().ToString("N");
                string hashed = HashHelper.HashPassword(password, salt);

                // --- DB operations ---
                using (var conn = new SqlConnection(_conn))
                {
                    Log("REGISTER opening DB");
                    conn.Open();
                    Log("REGISTER DB open OK");

                    // (409) user exists
                    const string checkSql = @"SELECT COUNT(*) FROM dbo.edge_users WHERE email=@Email OR username=@Username;";
                    using (var checkCmd = new SqlCommand(checkSql, conn))
                    {
                        checkCmd.Parameters.AddWithValue("@Email", email);
                        checkCmd.Parameters.AddWithValue("@Username", username);
                        int userCount = Convert.ToInt32(checkCmd.ExecuteScalar());
                        Log("REGISTER existence count=" + userCount);
                        if (userCount > 0)
                        {
                            return Fail(409, "User already exists");
                        }
                    }

                    // next profilestatus
                    int newProfile = 1;
                    using (var profCmd = new SqlCommand("SELECT MAX(profilestatus) FROM dbo.edge_users;", conn))
                    {
                        object val = profCmd.ExecuteScalar();
                        if (val != DBNull.Value && val != null)
                        {
                            int maxProfile = Convert.ToInt32(val);
                            newProfile = maxProfile + 1;
                        }
                    }
                    Log("REGISTER profilestatus=" + newProfile);

                    var now = DateTime.UtcNow;

                    const string insertSql = @"
INSERT INTO dbo.edge_users 
(username, password, mobilenumber, email, datecreated, profilestatus, requestid,
 lastlogin, lastloginIP, tokenstatus, tokencode, isLoggedIn, CreatedAt, ExpiredAt, Salt) 
VALUES 
(@username, @password, @mobilenumber, @email, @datecreated, @profilestatus, @requestid,
 @lastlogin, @lastloginIP, @tokenstatus, @tokencode, @isLoggedIn, @CreatedAt, @ExpiredAt, @Salt);";

                    using (var insCmd = new SqlCommand(insertSql, conn))
                    {
                        insCmd.Parameters.AddWithValue("@username", username);
                        insCmd.Parameters.AddWithValue("@password", hashed);
                        insCmd.Parameters.AddWithValue("@mobilenumber", (object)DBNull.Value);
                        insCmd.Parameters.AddWithValue("@email", email);
                        insCmd.Parameters.AddWithValue("@datecreated", now);
                        insCmd.Parameters.AddWithValue("@profilestatus", newProfile);
                        insCmd.Parameters.AddWithValue("@requestid", "ACTIVE");
                        insCmd.Parameters.AddWithValue("@lastlogin", DBNull.Value);
                        insCmd.Parameters.AddWithValue("@lastloginIP", DBNull.Value);
                        insCmd.Parameters.AddWithValue("@tokenstatus", DBNull.Value);
                        insCmd.Parameters.AddWithValue("@tokencode", DBNull.Value);
                        insCmd.Parameters.AddWithValue("@isLoggedIn", "OUT");
                        insCmd.Parameters.AddWithValue("@CreatedAt", DBNull.Value);
                        insCmd.Parameters.AddWithValue("@ExpiredAt", DBNull.Value);
                        insCmd.Parameters.AddWithValue("@Salt", salt);

                        var rows = insCmd.ExecuteNonQuery();
                        Log("REGISTER insert rows=" + rows);
                        if (rows != 1)
                            return Fail(500, "Insert returned unexpected row count");
                    }
                }

                Log("REGISTER SUCCESS");
                return _serializer.Serialize(new { success = true, message = "User created successfully." });
            }
            catch (SqlException sqlex)
            {
                Log("REGISTER SqlException: " + sqlex.Message);
                return Fail(500, "User creation failed (SQL)", sqlex);
            }
            catch (Exception ex)
            {
                Log("REGISTER Exception: " + ex.Message);
                return Fail(500, "User creation failed", ex);
            }
        }

        [WebMethod(Description = "Login and receive JWT cookie (SOAP).")]
        public string Login(string username, string password)
        {
            try
            {
                using (var conn = new SqlConnection(_conn))
                {
                    conn.Open();
                    Dictionary<string, object> user = null;
                    using (var cmd = new SqlCommand("SELECT TOP 1 * FROM dbo.edge_users WHERE username = @Username;", conn))
                    {
                        cmd.Parameters.AddWithValue("@Username", username);
                        using (var rdr = cmd.ExecuteReader())
                        {
                            if (rdr.Read())
                            {
                                var dict = new Dictionary<string, object>();
                                for (int i = 0; i < rdr.FieldCount; i++)
                                    dict[rdr.GetName(i)] = rdr.IsDBNull(i) ? null : rdr.GetValue(i);
                                user = dict;
                            }
                        }
                    }

                    if (user == null)
                        return Fail(404, "User not found");

                    var requestId = (user.ContainsKey("requestid") ? user["requestid"] :
                                    (user.ContainsKey("RequestID") ? user["RequestID"] : "ACTIVE")) as string ?? "ACTIVE";
                    if (!string.Equals(requestId, "ACTIVE", StringComparison.OrdinalIgnoreCase))
                        return Fail(403, "User is not active");

                    string dbHash = (user.ContainsKey("password") ? user["password"] : user["Password"]) as string;
                    string salt = (user.ContainsKey("Salt") ? user["Salt"] : null) as string ?? "";
                    bool passwordMatch = HashHelper.VerifyPassword(password, salt, dbHash);
                    if (!passwordMatch)
                        return Fail(401, "Incorrect password");

                    string localIP = GetLocalIPAddress();
                    var now = DateTime.UtcNow;
                    var expiresAt = now.AddHours(24);

                    using (var up = new SqlCommand(@"
                        UPDATE dbo.edge_users 
                        SET lastloginIP = @lastloginIP, CreatedAt = @CreatedAt, ExpiredAt = @ExpiredAt, lastlogin = @lastlogin, isLoggedIn = @isLoggedIn, tokenstatus = @tokenstatus
                        WHERE username = @username", conn))
                    {
                        up.Parameters.AddWithValue("@lastloginIP", localIP);
                        up.Parameters.AddWithValue("@CreatedAt", now);
                        up.Parameters.AddWithValue("@ExpiredAt", expiresAt);
                        up.Parameters.AddWithValue("@lastlogin", now);
                        up.Parameters.AddWithValue("@isLoggedIn", "IN");
                        up.Parameters.AddWithValue("@tokenstatus", "ACTIVE");
                        up.Parameters.AddWithValue("@username", username);
                        up.ExecuteNonQuery();
                    }

                    var claims = new Dictionary<string, object> {
                        {"sub", username},
                        {"iat", DateTimeOffset.UtcNow.ToUnixTimeSeconds() },
                        {"exp", new DateTimeOffset(expiresAt).ToUnixTimeSeconds() }
                    };
                    string tokenString = JwtHelper.CreateToken(claims, _secretKey);

                    var cookie = new HttpCookie("token", tokenString)
                    {
                        HttpOnly = true,
                        Secure = true,
                        SameSite = (SameSiteMode)Enum.Parse(typeof(SameSiteMode), "Strict"),
                        Expires = expiresAt
                    };
                    HttpContext.Current.Response.Cookies.Add(cookie);

                    return _serializer.Serialize(new { success = true, message = "User login successfully.", token = tokenString });
                }
            }
            catch (Exception ex)
            {
                return Fail(500, "An error occurred", ex);
            }
        }

        [WebMethod(Description = "Logout the current user (SOAP).")]
        public string Logout()
        {
            try
            {
                var token = HttpContext.Current.Request.Cookies["token"]?.Value;
                if (string.IsNullOrEmpty(token))
                    return Fail(401, "Unauthorized: No token provided");

                string username = null;
                try
                {
                    var payload = JwtHelper.ReadPayload(token);
                    if (payload != null && payload.ContainsKey("sub"))
                        username = payload["sub"] as string;
                }
                catch { }

                using (var conn = new SqlConnection(_conn))
                {
                    conn.Open();
                    using (var up = new SqlCommand(
                        "UPDATE dbo.edge_users SET IsLoggedIn = @IsLoggedIn , TokenCode = @TokenCode WHERE username = @username", conn))
                    {
                        up.Parameters.AddWithValue("@IsLoggedIn", "OUT");
                        up.Parameters.AddWithValue("@TokenCode", "INACTIVE");
                        up.Parameters.AddWithValue("@username", (object)username ?? DBNull.Value);
                        up.ExecuteNonQuery();
                    }
                }

                var expired = new HttpCookie("token", "") { Expires = DateTime.UtcNow.AddDays(-1) };
                HttpContext.Current.Response.Cookies.Add(expired);

                return _serializer.Serialize(new { success = true, message = "Logout Successful." });
            }
            catch (Exception ex)
            {
                return Fail(500, "An error occurred while logging out.", ex);
            }
        }

        // ---------------- helpers ----------------

        private static string ResolvePath(string p)
        {
            if (string.IsNullOrWhiteSpace(p)) return null;
            if (p.StartsWith("~"))
                return HttpContext.Current.Server.MapPath(p);
            return p;
        }

        private string Fail(int statusCode, string message, Exception ex = null)
        {
            try
            {
                // surface to telemetry module
                if (ex != null) HttpContext.Current.Items["__last_error"] = ex.ToString();
                else HttpContext.Current.Items["__last_error"] = message;

                HttpContext.Current.Response.StatusCode = statusCode;

                if (ex != null) Log($"FAIL {statusCode} {message}: {ex.Message}");
                else Log($"FAIL {statusCode} {message}");

                _errorCollector.Collect(ex != null ? ex : new Exception(message), HttpContext.Current.Request);

                // include error detail while debugging
                if (ex != null)
                    return _serializer.Serialize(new { success = false, message, error = ex.Message });
            }
            catch { /* swallow */ }

            return _serializer.Serialize(new { success = false, message });
        }

        private string GetLocalIPAddress()
        {
            try
            {
                string hostName = Dns.GetHostName();
                var host = Dns.GetHostEntry(hostName);
                foreach (var ip in host.AddressList)
                {
                    if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                        return ip.ToString();
                }
            }
            catch { }
            return "127.0.0.1";
        }
    }

    // ---- helpers unchanged below ----

    internal static class HashHelper
    {
        public static string HashPassword(string password, string salt)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                var bytes = Encoding.UTF8.GetBytes(password + salt);
                var hash = sha.ComputeHash(bytes);
                return Convert.ToBase64String(hash) + ":" + salt;
            }
        }

        public static bool VerifyPassword(string password, string salt, string stored)
        {
            if (string.IsNullOrEmpty(stored)) return false;
            string[] parts = stored.Split(':');
            string hashPart = parts[0];
            string saltPart = parts.Length > 1 ? parts[1] : salt;
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                var bytes = Encoding.UTF8.GetBytes(password + saltPart);
                var hash = sha.ComputeHash(bytes);
                string candidate = Convert.ToBase64String(hash);
                return SlowEquals(Encoding.UTF8.GetBytes(candidate), Encoding.UTF8.GetBytes(hashPart));
            }
        }

        private static bool SlowEquals(byte[] a, byte[] b)
        {
            uint diff = (uint)a.Length ^ (uint)b.Length;
            for (int i = 0; i < a.Length && i < b.Length; i++)
                diff |= (uint)(a[i] ^ (uint)b[i]);
            return diff == 0;
        }
    }

    internal static class JwtHelper
    {
        private static string Base64UrlEncode(byte[] input)
        {
            return Convert.ToBase64String(input).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        private static byte[] Base64UrlDecode(string input)
        {
            string padded = input.Replace('-', '+').Replace('_', '/');
            switch (padded.Length % 4)
            {
                case 2: padded += "=="; break;
                case 3: padded += "="; break;
            }
            return Convert.FromBase64String(padded);
        }

        public static string CreateToken(Dictionary<string, object> claims, string secret)
        {
            var header = new Dictionary<string, object> { { "alg", "HS256" }, { "typ", "JWT" } };
            var serializer = new JavaScriptSerializer();
            string headerJson = serializer.Serialize(header);
            string payloadJson = serializer.Serialize(claims);

            string headerB64 = Base64UrlEncode(Encoding.UTF8.GetBytes(headerJson));
            string payloadB64 = Base64UrlEncode(Encoding.UTF8.GetBytes(payloadJson));
            string toSign = headerB64 + "." + payloadB64;

            var key = Encoding.UTF8.GetBytes(secret);
            using (var hmac = new System.Security.Cryptography.HMACSHA256(key))
            {
                var sig = hmac.ComputeHash(Encoding.UTF8.GetBytes(toSign));
                string sigB64 = Base64UrlEncode(sig);
                return toSign + "." + sigB64;
            }
        }

        public static Dictionary<string, object> ReadPayload(string token)
        {
            var parts = token.Split('.');
            if (parts.Length != 3) return null;
            string payload = Encoding.UTF8.GetString(Base64UrlDecode(parts[1]));
            var serializer = new JavaScriptSerializer();
            return serializer.Deserialize<Dictionary<string, object>>(payload);
        }
    }

    public class ErrorCollector
    {
        public void Collect(string message, HttpRequest request)
        {
            try { System.Diagnostics.Trace.WriteLine($"[ERROR] {message} - {request?.HttpMethod} {request?.RawUrl}"); }
            catch { }
        }
        public void Collect(Exception ex, HttpRequest request)
        {
            try { System.Diagnostics.Trace.WriteLine($"[EXCEPTION] {ex.Message}\n{ex.StackTrace}"); }
            catch { }
        }
    }
}
