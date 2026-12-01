namespace NineFlow.Core;

/// <summary>
/// 群发模板：一条可反复发送给多个会话的消息（可选图片 + 可选文字）。
/// 图片以 PNG 字节存放在模板目录，模板里只记录相对文件名。
/// </summary>
public sealed class MassSendTemplate
{
    /// <summary>稳定标识，同时作为图片文件名（{Id}.png）。</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>列表里的显示名，留空时界面自动用内容摘要代替。</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>要粘贴发送的文字；可为空（仅图片）。</summary>
    public string Text { get; set; } = string.Empty;

    /// <summary>图片文件名（模板目录内相对路径）；空字符串表示无图。</summary>
    public string ImageFile { get; set; } = string.Empty;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasImage => !string.IsNullOrWhiteSpace(ImageFile);

    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasText => !string.IsNullOrWhiteSpace(Text);

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsEmpty => !HasImage && !HasText;

    /// <summary>类型徽标文案（图 + 文 / 纯文字 / 仅图片 / 空模板）。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string TypeBadge => (HasImage, HasText) switch
    {
        (true, true) => UiText.T("masssend.badge.imageText"),
        (false, true) => UiText.T("masssend.badge.textOnly"),
        (true, false) => UiText.T("masssend.badge.imageOnly"),
        _ => UiText.T("masssend.badge.empty"),
    };

    /// <summary>列表条目的摘要文字：有名字用名字，否则取文字开头，再否则用图片文件名。</summary>
    public string Summary()
    {
        if (!string.IsNullOrWhiteSpace(Name)) return Name;
        if (HasText)
        {
            string trimmed = Text.Trim().ReplaceLineEndings(" ");
            return trimmed.Length <= 24 ? trimmed : trimmed[..24] + "…";
        }

        return HasImage ? ImageFile : UiText.T("masssend.badge.empty");
    }
}
