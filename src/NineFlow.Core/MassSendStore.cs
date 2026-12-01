using System.Text.Json;

namespace NineFlow.Core;

/// <summary>群发面板的全局设置（会话数 / 间隔 / 发送键），随模板一起落盘。</summary>
public sealed class MassSendOptions
{
    public const int MinIntervalMs = 300;
    public const int DefaultCycleCount = 50;
    public const int DefaultIntervalMs = 2500;

    public int CycleCount { get; set; } = DefaultCycleCount;

    public int IntervalMs { get; set; } = DefaultIntervalMs;

    /// <summary>true = 用 Ctrl+Enter 发送（企业微信里关闭了「回车发送」时的设置）。</summary>
    public bool SendWithCtrlEnter { get; set; }

    /// <summary>返回参数的合法副本：次数至少为 1，间隔不低于下限。</summary>
    public MassSendOptions Clamped() => new()
    {
        CycleCount = Math.Max(1, CycleCount),
        IntervalMs = Math.Max(MinIntervalMs, IntervalMs),
        SendWithCtrlEnter = SendWithCtrlEnter,
    };
}

/// <summary>
/// 群发模板的落盘存储：exe 旁 templates 目录（只读时退回 %LOCALAPPDATA%\NineFlow\templates）。
/// 元数据是一个 templates.json，图片按 {Id}.png 单独存放。
/// </summary>
public sealed class MassSendStore
{
    private const string FileName = "templates.json";

    private sealed class StoreFile
    {
        public List<MassSendTemplate> Templates { get; set; } = new();
        public MassSendOptions Settings { get; set; } = new();
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
    };

    /// <summary>模板目录（含 templates.json 与图片文件）。</summary>
    public string DirectoryPath { get; }

    private MassSendStore(string directoryPath) => DirectoryPath = directoryPath;

    /// <summary>默认目录：exe 旁优先（便携语义），不可写时退回本地应用数据。</summary>
    public static MassSendStore CreateDefault()
    {
        try
        {
            string portable = Path.Combine(AppContext.BaseDirectory, "templates");
            System.IO.Directory.CreateDirectory(portable);
            string probe = Path.Combine(portable, ".write-probe");
            File.WriteAllText(probe, "1");
            File.Delete(probe);
            return new MassSendStore(portable);
        }
        catch (Exception)
        {
            string fallback = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "NineFlow", "templates");
            System.IO.Directory.CreateDirectory(fallback);
            return new MassSendStore(fallback);
        }
    }

    /// <summary>测试或自定义位置用。</summary>
    public static MassSendStore At(string directoryPath)
    {
        System.IO.Directory.CreateDirectory(directoryPath);
        return new MassSendStore(directoryPath);
    }

    public MassSendOptions Settings { get; set; } = new();

    /// <summary>
    /// 读取全部模板与设置。文件不存在返回空列表；JSON 损坏也返回空列表并把坏文件改名留档，
    /// 不让用户的内容被下一次保存悄悄覆盖。
    /// </summary>
    public List<MassSendTemplate> Load()
    {
        string path = Path.Combine(DirectoryPath, FileName);
        if (!File.Exists(path))
        {
            Settings = new MassSendOptions();
            return new List<MassSendTemplate>();
        }

        try
        {
            var file = JsonSerializer.Deserialize<StoreFile>(File.ReadAllText(path), JsonOptions);
            if (file == null)
            {
                Quarantine(path);
                Settings = new MassSendOptions();
                return new List<MassSendTemplate>();
            }

            Settings = Normalize(file.Settings);            var templates = new List<MassSendTemplate>();
            foreach (var template in file.Templates)
            {
                templates.Add(new MassSendTemplate
                {
                    Id = string.IsNullOrWhiteSpace(template.Id) ? Guid.NewGuid().ToString("N") : template.Id,
                    Name = template.Name ?? string.Empty,
                    Text = template.Text ?? string.Empty,
                    ImageFile = template.ImageFile ?? string.Empty,
                });
            }

            return templates;
        }
        catch (Exception)
        {
            Quarantine(path);
            Settings = new MassSendOptions();
            return new List<MassSendTemplate>();
        }
    }

    /// <summary>保存全部模板与设置，并清理不再被任何模板引用的图片文件。</summary>
    public void SaveAll(IReadOnlyList<MassSendTemplate> templates)
    {
        var file = new StoreFile
        {
            Templates = templates.ToList(),
            Settings = Settings,
        };

        string path = Path.Combine(DirectoryPath, FileName);
        string temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(file, JsonOptions));
        File.Move(temp, path, overwrite: true);

        CleanupOrphanImages(templates);
    }

    /// <summary>把 PNG 字节写成模板的图片文件（覆盖旧图），并回填模板的 ImageFile。</summary>
    public void SaveImage(MassSendTemplate template, byte[] png)
    {
        string name = template.Id + ".png";
        File.WriteAllBytes(Path.Combine(DirectoryPath, name), png);
        template.ImageFile = name;
    }

    /// <summary>读取模板的图片字节；文件缺失返回 null（调用方按无图处理，不让用户卡死）。</summary>
    public byte[]? ReadImage(MassSendTemplate template)
    {
        if (!template.HasImage) return null;
        string path = Path.Combine(DirectoryPath, template.ImageFile);
        return File.Exists(path) ? File.ReadAllBytes(path) : null;
    }

    /// <summary>删除模板的图片文件并清空 ImageFile。</summary>
    public void DeleteImage(MassSendTemplate template)
    {
        if (!template.HasImage) return;
        string path = Path.Combine(DirectoryPath, template.ImageFile);
        if (File.Exists(path)) File.Delete(path);
        template.ImageFile = string.Empty;
    }

    private void CleanupOrphanImages(IReadOnlyList<MassSendTemplate> templates)
    {
        var referenced = templates
            .Where(t => t.HasImage)
            .Select(t => t.ImageFile)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (string file in System.IO.Directory.EnumerateFiles(DirectoryPath, "*.png"))
        {
            string name = Path.GetFileName(file);
            if (!referenced.Contains(name))
            {
                try
                {
                    File.Delete(file);
                }
                catch (Exception)
                {
                    // 删不掉（被占用等）就留着，不影响主流程
                }
            }
        }
    }

    private static void Quarantine(string path)
    {
        try
        {
            File.Move(path, path + ".corrupt-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        }
        catch (Exception)
        {
            // 隔离失败就先留着，避免把用户内容弄丢
        }
    }

    private static MassSendOptions Normalize(MassSendOptions options) => new()
    {
        CycleCount = options.CycleCount <= 0 ? MassSendOptions.DefaultCycleCount : options.CycleCount,
        IntervalMs = options.IntervalMs < MassSendOptions.MinIntervalMs
            ? MassSendOptions.DefaultIntervalMs
            : options.IntervalMs,
        SendWithCtrlEnter = options.SendWithCtrlEnter,
    };
}
