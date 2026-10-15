using System.Collections.Concurrent;
using OpenCvSharp;
using ThisDLL.Core.Services;

namespace ThisDLL.Infrastructure.Camera.Engine
{
    /// <summary>叠加图片缓存条目：Bgr（3 通道）+ Mask（alpha 掩膜，CopyTo 用）</summary>
    internal sealed class OverlayImageEntry
    {
        public Mat Bgr;
        public Mat Mask;
        public DateTime SourceLastWriteUtc;
        public long SourceLength;
        public long LastUsedTicks;

        public Size Size => new(Bgr?.Cols ?? 0, Bgr?.Rows ?? 0);

        public void Dispose()
        {
            Bgr?.Dispose();
            Mask?.Dispose();
            Bgr = null;
            Mask = null;
        }
    }

    /// <summary>
    /// 滤镜图片缓存：按「文件名 + 目标尺寸」缓存解码/缩放结果，以源文件时间戳与大小做失效判定
    /// （替换图片无需重启即生效），LRU 上限并 Dispose 防 Mat 泄漏。绝不在每帧做 ImRead/Resize。
    /// 透明度在绘制时与画面混合，因此不参与缓存键。
    /// </summary>
    internal static class OverlayImageCache
    {
        private const int MaxEntries = 12;
        private const int MaxDimension = 4096;
        private const string NaturalPrefix = "src:";
        private const string ScaledPrefix = "dst:";

        private static readonly string OverlayDirectory = Path.Combine(AppContext.BaseDirectory, "runtime", "overlays");
        private static readonly ConcurrentDictionary<string, OverlayImageEntry> Entries = new(StringComparer.Ordinal);
        private static readonly HashSet<string> WarnedMissing = new(StringComparer.OrdinalIgnoreCase);
        private static readonly object Sync = new();

        /// <summary>叠加图片存放目录（主程序目录\runtime\overlays）</summary>
        public static string Directory => OverlayDirectory;

        /// <summary>确保目录存在（写入路径在启动时调用）</summary>
        public static void EnsurePhysicalDirectory()
        {
            try
            {
                System.IO.Directory.CreateDirectory(OverlayDirectory);
            }
            catch
            {
                // 目录不可创建时由上传接口回报错误，不阻断启动
            }
        }

        /// <summary>取图片原始尺寸（顺带把原图解码进缓存）；文件缺失/非法返回 false</summary>
        public static bool TryGetNaturalSize(string name, out Size size, Logger logger)
        {
            size = default;

            var path = ResolvePath(name);
            if (path == null)
            {
                WarnMissing(name, logger);
                return false;
            }

            var entry = GetOrLoadNatural(name, path, logger);
            if (entry == null) return false;

            size = entry.Size;
            return true;
        }

        /// <summary>取按目标尺寸缩放后的叠加图（带 alpha 掩膜）；失败返回 false（调用方跳过叠加）</summary>
        public static bool TryGet(string name, int targetWidth, int targetHeight, out OverlayImageEntry entry, Logger logger)
        {
            entry = null;

            var path = ResolvePath(name);
            if (path == null)
            {
                WarnMissing(name, logger);
                return false;
            }

            targetWidth = Math.Clamp(targetWidth, 8, MaxDimension);
            targetHeight = Math.Clamp(targetHeight, 8, MaxDimension);
            var key = ScaledPrefix + name + "|" + targetWidth + "x" + targetHeight;

            var natural = GetOrLoadNatural(name, path, logger);
            if (natural == null) return false;

            if (Entries.TryGetValue(key, out var cached) && IsFresh(cached, path) && cached.Bgr != null)
            {
                cached.LastUsedTicks = DateTime.UtcNow.Ticks;
                entry = cached;
                return true;
            }

            Mat bgr = null;
            Mat mask = null;
            try
            {
                lock (Sync)
                {
                    var shrinking = (long)targetWidth * targetHeight < (long)natural.Bgr.Cols * natural.Bgr.Rows;
                    bgr = new Mat();
                    Cv2.Resize(natural.Bgr, bgr, new Size(targetWidth, targetHeight), 0, 0,
                        shrinking ? InterpolationFlags.Area : InterpolationFlags.Linear);
                    mask = new Mat();
                    Cv2.Resize(natural.Mask, mask, new Size(targetWidth, targetHeight), 0, 0, InterpolationFlags.Nearest);
                }
            }
            catch (Exception ex)
            {
                bgr?.Dispose();
                mask?.Dispose();
                logger?.Warning($"[Overlay] 叠加图片缩放失败（{name}）：{ex.Message}");
                return false;
            }

            var built = new OverlayImageEntry
            {
                Bgr = bgr,
                Mask = mask,
                SourceLastWriteUtc = GetLastWriteUtc(path),
                SourceLength = GetLength(path),
                LastUsedTicks = DateTime.UtcNow.Ticks
            };

            Store(key, built);
            entry = built;
            return true;
        }

        // ---------- 内部实现 ----------

        private static OverlayImageEntry GetOrLoadNatural(string name, string path, Logger logger)
        {
            var key = NaturalPrefix + name;

            if (Entries.TryGetValue(key, out var cached) && IsFresh(cached, path) && cached.Bgr != null)
            {
                cached.LastUsedTicks = DateTime.UtcNow.Ticks;
                return cached;
            }

            OverlayImageEntry loaded;
            try
            {
                using var source = Cv2.ImRead(path, ImreadModes.Unchanged);
                if (source == null || source.Empty())
                {
                    logger?.Warning($"[Overlay] 叠加图片无法解码（{name}）：{path}");
                    return null;
                }

                var bgr = new Mat();
                var mask = new Mat();

                if (source.Channels() == 4)
                {
                    Cv2.CvtColor(source, bgr, ColorConversionCodes.BGRA2BGR);
                    var channels = source.Split();
                    try
                    {
                        Cv2.Threshold(channels[3], mask, 1, 255, ThresholdTypes.Binary);
                    }
                    finally
                    {
                        foreach (var channel in channels) channel.Dispose();
                    }
                }
                else if (source.Channels() == 1)
                {
                    Cv2.CvtColor(source, bgr, ColorConversionCodes.GRAY2BGR);
                    mask = new Mat(source.Rows, source.Cols, MatType.CV_8UC1, Scalar.All(255));
                }
                else
                {
                    source.CopyTo(bgr);
                    mask = new Mat(source.Rows, source.Cols, MatType.CV_8UC1, Scalar.All(255));
                }

                if (bgr.Cols > MaxDimension || bgr.Rows > MaxDimension)
                {
                    bgr.Dispose();
                    mask.Dispose();
                    logger?.Warning($"[Overlay] 叠加图片尺寸超过 {MaxDimension}px，已忽略（{name}）");
                    return null;
                }

                loaded = new OverlayImageEntry
                {
                    Bgr = bgr,
                    Mask = mask,
                    SourceLastWriteUtc = GetLastWriteUtc(path),
                    SourceLength = GetLength(path),
                    LastUsedTicks = DateTime.UtcNow.Ticks
                };
            }
            catch (Exception ex)
            {
                logger?.Warning($"[Overlay] 叠加图片加载失败（{name}）：{ex.Message}");
                return null;
            }

            Store(key, loaded);
            return loaded;
        }

        /// <summary>缓存条目是否与磁盘文件一致（时间戳 + 大小，替换图片即自动失效）</summary>
        private static bool IsFresh(OverlayImageEntry entry, string path) =>
            entry.SourceLastWriteUtc == GetLastWriteUtc(path) && entry.SourceLength == GetLength(path);

        private static void Store(string key, OverlayImageEntry entry)
        {
            lock (Sync)
            {
                if (Entries.TryGetValue(key, out var old) && !ReferenceEquals(old, entry))
                {
                    old.Dispose();
                }

                Entries[key] = entry;

                // LRU 淘汰：超出上限时释放最久未使用的条目
                while (Entries.Count > MaxEntries)
                {
                    var victimKey = Entries.OrderBy(kv => kv.Value.LastUsedTicks).Select(kv => kv.Key).FirstOrDefault();
                    if (victimKey == null) break;
                    if (Entries.TryRemove(victimKey, out var victim)) victim.Dispose();
                }
            }
        }

        /// <summary>读取图片宽高（失败返回 0，供图片库列表展示，不参与缓存）</summary>
        public static (int Width, int Height) TryReadSize(string path)
        {
            try
            {
                using var mat = Cv2.ImRead(path, ImreadModes.Unchanged);
                return mat == null || mat.Empty() ? (0, 0) : (mat.Cols, mat.Rows);
            }
            catch
            {
                return (0, 0);
            }
        }

        /// <summary>目录内文件名解析（拒绝路径穿越与非法字符，结果必须落在叠加目录内）</summary>
        public static string ResolvePath(string name)
        {
            if (!IsSafeName(name)) return null;

            var full = Path.Combine(OverlayDirectory, name);
            if (!File.Exists(full)) return null;
            return full;
        }

        /// <summary>文件名安全校验：仅字母数字与 . _ -，长度 ≤64，非 Windows 保留名</summary>
        public static bool IsSafeName(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > 64) return false;
            if (name.Contains("..") || name.Contains('/') || name.Contains('\\') || name.Contains(':')) return false;

            foreach (var c in name)
            {
                if (!(char.IsLetterOrDigit(c) || c == '.' || c == '_' || c == '-')) return false;
            }

            var stem = Path.GetFileNameWithoutExtension(name).ToUpperInvariant();
            string[] reserved = { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };
            return !reserved.Contains(stem);
        }

        private static void WarnMissing(string name, Logger logger)
        {
            var key = string.IsNullOrWhiteSpace(name) ? "(空)" : name;
            lock (Sync)
            {
                if (!WarnedMissing.Add(key)) return;
            }

            logger?.Warning($"[Overlay] 叠加图片不存在或名称非法（{key}）：请确认已上传到 {OverlayDirectory}");
        }

        private static DateTime GetLastWriteUtc(string path)
        {
            try { return File.GetLastWriteTimeUtc(path); } catch { return DateTime.MinValue; }
        }

        private static long GetLength(string path)
        {
            try { return new FileInfo(path).Length; } catch { return -1; }
        }
    }
}
