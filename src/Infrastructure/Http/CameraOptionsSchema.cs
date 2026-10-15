using System.Text.Json;

namespace ThisDLL.Infrastructure.Http
{
    /// <summary>下拉选项</summary>
    internal sealed class OptionSelectItem
    {
        public string Value { get; set; }
        public string Label { get; set; }
    }

    /// <summary>条件显隐（如「自定义」时才显示宽/高）</summary>
    internal sealed class OptionVisibleWhen
    {
        public string Key { get; set; }
        public string Eq { get; set; }
    }

    /// <summary>单个配置控件</summary>
    internal sealed class OptionControl
    {
        public string Key { get; set; }
        public string Label { get; set; }
        /// <summary>bool | int | float | string | select | image</summary>
        public string Type { get; set; }
        public object Default { get; set; }
        public double? Min { get; set; }
        public double? Max { get; set; }
        public double? Step { get; set; }
        public int? MaxLength { get; set; }
        public List<OptionSelectItem> Options { get; set; }
        public OptionVisibleWhen VisibleWhen { get; set; }
        /// <summary>select 的取值类型：string（默认）| int | float —— 决定前端提交时是否按数字转换</summary>
        public string ValueKind { get; set; }
        /// <summary>可选提示（如人脸级联缺失）</summary>
        public string Warning { get; set; }
    }

    /// <summary>分组</summary>
    internal sealed class OptionGroup
    {
        public string Id { get; set; }
        public string Label { get; set; }
        public List<OptionControl> Controls { get; set; } = new();
    }

    /// <summary>单项校验失败原因</summary>
    internal sealed class OptionValidationError
    {
        public string Key { get; set; }
        public string Reason { get; set; }
    }

    /// <summary>
    /// 摄像头设置 schema 与保存校验（与 StreamOptions 一一对应）。
    /// 前端按本 schema 渲染控件、后端按本 schema 校验，删除/新增参数只改这里，彻底消除前后端字段漂移。
    /// </summary>
    internal static class CameraOptionsSchema
    {
        public const int SchemaVersion = 2;

        private static readonly string[] OverlayPositionValues =
        {
            "top-left", "top-center", "top-right", "middle-left", "center",
            "middle-right", "bottom-left", "bottom-center", "bottom-right", "custom"
        };

        private static readonly string[] ResolutionValues =
        {
            "original", "320x240", "640x480", "800x600", "1280x720", "1920x1080", "custom"
        };

        private static readonly string[] ResolutionLabels =
        {
            "保持原始", "320x240", "640x480", "800x600", "1280x720", "1920x1080", "自定义"
        };

        private static Dictionary<string, OptionControl> _controlMap;

        /// <summary>构建分组控件（faceCascadeAvailable=false 时在「人脸检测」上加缺失告警）</summary>
        public static List<OptionGroup> BuildGroups(bool faceCascadeAvailable)
        {
            var groups = new List<OptionGroup>
            {
                new OptionGroup
                {
                    Id = "resolution", Label = "分辨率",
                    Controls = new List<OptionControl>
                    {
                        Select("resolution", "输出分辨率", "original", ResolutionValues, ResolutionLabels),
                        Number("outputWidth", "宽", 640, 64, 4096, 2, When("resolution", "custom")),
                        Number("outputHeight", "高", 480, 64, 4096, 2, When("resolution", "custom"))
                    }
                },
                new OptionGroup
                {
                    Id = "geometry", Label = "几何变换",
                    Controls = new List<OptionControl>
                    {
                        Bool("flip", "翻转", false),
                        Select("flipCode", "翻转方向", "1", new[] { "1", "0", "-1" }, new[] { "水平", "垂直", "对角" }, "int"),
                        Bool("rotate", "旋转", false),
                        Decimal("rotateAngle", "旋转角度", 90, 0, 360, 1)
                    }
                },
                new OptionGroup
                {
                    Id = "enhance", Label = "图像增强",
                    Controls = new List<OptionControl>
                    {
                        Bool("histogramEqualize", "直方图均衡化", false),
                        Bool("medianBlur", "中值滤波", false),
                        Number("medianKernelSize", "中值核大小（奇数）", 5, 3, 15, 2),
                        Bool("bilateralFilter", "双边滤波", false),
                        Number("bilateralD", "双边 D", 9, 1, 15, 1),
                        Number("bilateralSigmaColor", "双边 σColor", 75, 1, 300, 1),
                        Number("bilateralSigmaSpace", "双边 σSpace", 75, 1, 300, 1)
                    }
                },
                new OptionGroup
                {
                    Id = "colorFilter", Label = "颜色过滤",
                    Controls = new List<OptionControl>
                    {
                        Bool("colorFilter", "启用 HSV 颜色过滤", false),
                        Number("colorMinH", "H 最小", 0, 0, 180, 1),
                        Number("colorMaxH", "H 最大", 180, 0, 180, 1),
                        Number("colorMinS", "S 最小", 50, 0, 255, 1),
                        Number("colorMaxS", "S 最大", 255, 0, 255, 1),
                        Number("colorMinV", "V 最小", 50, 0, 255, 1),
                        Number("colorMaxV", "V 最大", 255, 0, 255, 1)
                    }
                },
                new OptionGroup
                {
                    Id = "face", Label = "人脸检测",
                    Controls = new List<OptionControl>
                    {
                        Bool("faceDetection", "启用人脸检测", false,
                            faceCascadeAvailable ? null : "人脸级联文件缺失，该开关不会生效（请检查 config 目录）")
                    }
                },
                new OptionGroup
                {
                    Id = "motion", Label = "运动检测",
                    Controls = new List<OptionControl>
                    {
                        Bool("motionDetection", "启用运动检测", false),
                        Decimal("motionThreshold", "运动阈值", 25, 1, 100, 1)
                    }
                },
                new OptionGroup
                {
                    Id = "qr", Label = "二维码检测",
                    Controls = new List<OptionControl>
                    {
                        Bool("qrCodeDetection", "启用二维码检测", false)
                    }
                },
                new OptionGroup
                {
                    Id = "overlay", Label = "图片叠加",
                    Controls = new List<OptionControl>
                    {
                        Bool("overlayImageEnabled", "启用图片叠加", false),
                        Image("overlayImageName", "叠加图片"),
                        Select("overlayPosition", "位置", "bottom-right", OverlayPositionValues,
                            new[] { "左上", "上中", "右上", "左中", "居中", "右中", "左下", "下中", "右下", "自定义" }),
                        Number("overlayX", "自定义 X（像素）", 0, 0, 4096, 1, When("overlayPosition", "custom")),
                        Number("overlayY", "自定义 Y（像素）", 0, 0, 4096, 1, When("overlayPosition", "custom")),
                        Decimal("overlayScale", "宽度占比", 0.2, 0.05, 1, 0.01),
                        Decimal("overlayOpacity", "透明度", 1, 0.1, 1, 0.05),
                        Bool("overlayKeepAspect", "保持宽高比", true)
                    }
                },
                new OptionGroup
                {
                    Id = "watermark", Label = "水印与编码",
                    Controls = new List<OptionControl>
                    {
                        Bool("watermark", "文字水印", false),
                        Text("watermarkText", "水印文字", "OpenCV", 64),
                        Bool("drawTimestamp", "显示时间戳", false),
                        Bool("drawFps", "显示 FPS", false),
                        Number("jpegQuality", "JPEG 质量", 75, 10, 100, 1)
                    }
                }
            };

            return groups;
        }

        /// <summary>schema 内全部合法键（保存校验的白名单）</summary>
        public static HashSet<string> AllowedKeys()
        {
            var map = GetControlMap();
            return new HashSet<string>(map.Keys, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 校验前端提交的键值：未知/已删键进 unknownKeys；类型与范围错误进 errors。
        /// overlayImageExists 用于校验叠加图片是否真实存在于图片库。
        /// </summary>
        public static bool TryValidate(IDictionary<string, JsonElement> posted,
            Func<string, bool> overlayImageExists,
            out List<OptionValidationError> errors,
            out List<string> unknownKeys)
        {
            errors = new List<OptionValidationError>();
            unknownKeys = new List<string>();
            var map = GetControlMap();

            foreach (var pair in posted)
            {
                if (!map.TryGetValue(pair.Key, out var control))
                {
                    unknownKeys.Add(pair.Key);
                    continue;
                }

                var value = pair.Value;
                switch (control.Type)
                {
                    case "bool":
                        if (value.ValueKind != JsonValueKind.True && value.ValueKind != JsonValueKind.False)
                        {
                            errors.Add(Fail(pair.Key, "需为布尔值"));
                        }
                        break;

                    case "int":
                        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var intValue))
                        {
                            errors.Add(Fail(pair.Key, "需为整数"));
                            break;
                        }
                        if (control.Min.HasValue && intValue < control.Min.Value)
                        {
                            errors.Add(Fail(pair.Key, $"不得小于 {control.Min.Value}"));
                        }
                        else if (control.Max.HasValue && intValue > control.Max.Value)
                        {
                            errors.Add(Fail(pair.Key, $"不得大于 {control.Max.Value}"));
                        }
                        break;

                    case "float":
                        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var doubleValue))
                        {
                            errors.Add(Fail(pair.Key, "需为数字"));
                            break;
                        }
                        if (control.Min.HasValue && doubleValue < control.Min.Value)
                        {
                            errors.Add(Fail(pair.Key, $"不得小于 {control.Min.Value}"));
                        }
                        else if (control.Max.HasValue && doubleValue > control.Max.Value)
                        {
                            errors.Add(Fail(pair.Key, $"不得大于 {control.Max.Value}"));
                        }
                        break;

                    case "string":
                    case "image":
                        if (value.ValueKind != JsonValueKind.String)
                        {
                            errors.Add(Fail(pair.Key, "需为字符串"));
                            break;
                        }
                        var text = value.GetString() ?? "";
                        if (control.MaxLength.HasValue && text.Length > control.MaxLength.Value)
                        {
                            errors.Add(Fail(pair.Key, $"长度不得超过 {control.MaxLength.Value}"));
                        }
                        else if (control.Type == "image" && text.Length > 0 && overlayImageExists != null && !overlayImageExists(text))
                        {
                            errors.Add(Fail(pair.Key, "图片不存在，请先上传到图片库"));
                        }
                        break;

                    case "select":
                        // 数值型下拉（如 flipCode）允许字符串或数字提交，供前端与脚本两种调用方式
                        var selected = value.ValueKind == JsonValueKind.String ? value.GetString() ?? ""
                            : value.ValueKind == JsonValueKind.Number ? value.GetRawText()
                            : null;
                        if (selected == null)
                        {
                            errors.Add(Fail(pair.Key, "需为字符串"));
                            break;
                        }
                        if (control.Options != null && control.Options.All(o => o.Value != selected))
                        {
                            errors.Add(Fail(pair.Key, $"取值只能是 {string.Join("/", control.Options.Select(o => o.Value))}"));
                            break;
                        }
                        if (control.ValueKind == "int" && !int.TryParse(selected, out _))
                        {
                            errors.Add(Fail(pair.Key, "需为整数"));
                        }
                        else if (control.ValueKind == "float" && !double.TryParse(selected, out _))
                        {
                            errors.Add(Fail(pair.Key, "需为数字"));
                        }
                        break;
                }
            }

            // 开启叠加时必须给出有效图片
            if (!errors.Any(e => e.Key == "overlayImageName") &&
                posted.TryGetValue("overlayImageEnabled", out var enabled) && enabled.ValueKind == JsonValueKind.True)
            {
                var name = posted.TryGetValue("overlayImageName", out var nameElement) && nameElement.ValueKind == JsonValueKind.String
                    ? nameElement.GetString() ?? ""
                    : "";
                if (name.Length == 0)
                {
                    errors.Add(Fail("overlayImageName", "启用图片叠加时必须选择一张图片"));
                }
            }

            return errors.Count == 0 && unknownKeys.Count == 0;
        }

        // ---------- 内部辅助 ----------

        private static Dictionary<string, OptionControl> GetControlMap()
        {
            if (_controlMap != null) return _controlMap;

            var map = new Dictionary<string, OptionControl>(StringComparer.OrdinalIgnoreCase);
            foreach (var group in BuildGroups(true))
            {
                foreach (var control in group.Controls) map[control.Key] = control;
            }

            _controlMap = map;
            return _controlMap;
        }

        private static OptionValidationError Fail(string key, string reason) => new() { Key = key, Reason = reason };

        private static OptionVisibleWhen When(string key, string value) => new() { Key = key, Eq = value };

        private static OptionControl Bool(string key, string label, bool defaultValue, string warning = null) =>
            new() { Key = key, Label = label, Type = "bool", Default = defaultValue, Warning = warning };

        private static OptionControl Number(string key, string label, int defaultValue, int min, int max, double step, OptionVisibleWhen visibleWhen = null) =>
            new() { Key = key, Label = label, Type = "int", Default = defaultValue, Min = min, Max = max, Step = step, VisibleWhen = visibleWhen };

        private static OptionControl Decimal(string key, string label, double defaultValue, double min, double max, double step) =>
            new() { Key = key, Label = label, Type = "float", Default = defaultValue, Min = min, Max = max, Step = step };

        private static OptionControl Text(string key, string label, string defaultValue, int maxLength) =>
            new() { Key = key, Label = label, Type = "string", Default = defaultValue, MaxLength = maxLength };

        private static OptionControl Image(string key, string label) =>
            new() { Key = key, Label = label, Type = "image", Default = "" };

        private static OptionControl Select(string key, string label, string defaultValue, string[] values, string[] labels, string valueKind = null) =>
            new()
            {
                Key = key, Label = label, Type = "select", Default = defaultValue, ValueKind = valueKind,
                Options = values.Select((v, i) => new OptionSelectItem { Value = v, Label = i < labels.Length ? labels[i] : v }).ToList()
            };
    }
}
