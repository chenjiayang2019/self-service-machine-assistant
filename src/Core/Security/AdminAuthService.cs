using System.Security.Cryptography;
using System.Text;
using ThisDLL.Core.Services;

namespace ThisDLL.Core.Security
{
    /// <summary>
    /// 管理员密码服务：PBKDF2-SHA256 哈希存储、试错锁定、审计日志。
    /// 密码哈希存储于 settings.xml 的 Security.AdminPasswordHash，为空时使用初始密码。
    /// </summary>
    public sealed class AdminAuthService
    {
        /// <summary>初始密码（AdminPasswordHash 为空时生效，部署后应尽快通过 --set-admin-password 修改）</summary>
        public const string DefaultPassword = "admin123";

        private const int Iterations = 100_000;
        private const int SaltSize = 16;
        private const int HashSize = 32;
        private const string HashPrefix = "PBKDF2-SHA256";

        private readonly Settings _settings;
        private readonly Logger _logger;
        private readonly object _sync = new();

        private int _failedAttempts;
        private DateTime _lockoutUntil = DateTime.MinValue;

        public AdminAuthService(Settings settings, Logger logger)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        /// <summary>是否尚未设置过自定义密码（仍在使用初始密码）</summary>
        public bool UsesDefaultPassword => string.IsNullOrEmpty(GetStoredHash());

        public bool IsLockedOut(out int remainingSeconds)
        {
            lock (_sync)
            {
                var now = DateTime.Now;
                if (_lockoutUntil > now)
                {
                    remainingSeconds = (int)Math.Ceiling((_lockoutUntil - now).TotalSeconds);
                    return true;
                }

                remainingSeconds = 0;
                return false;
            }
        }

        /// <summary>校验管理员密码，含试错计数与锁定</summary>
        public bool Verify(string password, out string error)
        {
            lock (_sync)
            {
                var now = DateTime.Now;
                if (_lockoutUntil > now)
                {
                    var remaining = (int)Math.Ceiling((_lockoutUntil - now).TotalSeconds);
                    error = $"尝试次数过多，请 {remaining} 秒后重试";
                    return false;
                }

                var stored = GetStoredHash();
                var success = string.IsNullOrEmpty(stored)
                    ? password == DefaultPassword
                    : VerifyPbkdf2(password ?? "", stored);

                if (success)
                {
                    _failedAttempts = 0;
                    _lockoutUntil = DateTime.MinValue;
                    _logger.Info("[AdminAuth] 管理员密码验证通过");
                    error = null;
                    return true;
                }

                var maxAttempts = _settings.Security?.MaxPasswordAttempts ?? 5;
                if (maxAttempts <= 0) maxAttempts = 5;
                var lockoutMinutes = _settings.Security?.LockoutMinutes ?? 10;
                if (lockoutMinutes <= 0) lockoutMinutes = 10;

                _failedAttempts++;
                _logger.Warning($"[AdminAuth] 管理员密码验证失败（{_failedAttempts}/{maxAttempts}）");

                if (_failedAttempts >= maxAttempts)
                {
                    _lockoutUntil = now.AddMinutes(lockoutMinutes);
                    _failedAttempts = 0;
                    _logger.Warning($"[AdminAuth] 失败次数超限，已锁定 {lockoutMinutes} 分钟");
                    error = $"错误次数过多，已锁定 {lockoutMinutes} 分钟";
                }
                else
                {
                    error = $"密码错误，还可尝试 {maxAttempts - _failedAttempts} 次";
                }

                return false;
            }
        }

        /// <summary>设置新密码并持久化（同时清零试错状态）</summary>
        public void SetPassword(string password)
        {
            if (string.IsNullOrWhiteSpace(password) || password.Length < 6)
            {
                throw new ArgumentException("密码长度至少 6 位", nameof(password));
            }

            _settings.Security ??= new SecuritySettings();
            _settings.Security.AdminPasswordHash = CreateHash(password);
            _settings.Save();

            lock (_sync)
            {
                _failedAttempts = 0;
                _lockoutUntil = DateTime.MinValue;
            }

            _logger.Info("[AdminAuth] 管理员密码已更新");
        }

        private string GetStoredHash()
        {
            return _settings.Security?.AdminPasswordHash ?? "";
        }

        private static string CreateHash(string password)
        {
            var salt = RandomNumberGenerator.GetBytes(SaltSize);
            var hash = Rfc2898DeriveBytes.Pbkdf2(
                Encoding.UTF8.GetBytes(password), salt, Iterations, HashAlgorithmName.SHA256, HashSize);
            return $"{HashPrefix}${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
        }

        private static bool VerifyPbkdf2(string password, string stored)
        {
            try
            {
                var parts = stored.Split('$');
                if (parts.Length != 4 || parts[0] != HashPrefix) return false;
                if (!int.TryParse(parts[1], out var iterations) || iterations <= 0) return false;

                var salt = Convert.FromBase64String(parts[2]);
                var expected = Convert.FromBase64String(parts[3]);
                var actual = Rfc2898DeriveBytes.Pbkdf2(
                    Encoding.UTF8.GetBytes(password ?? ""), salt, iterations, HashAlgorithmName.SHA256, expected.Length);

                return CryptographicOperations.FixedTimeEquals(actual, expected);
            }
            catch
            {
                return false;
            }
        }
    }
}