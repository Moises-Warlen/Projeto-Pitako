using System.Collections.Concurrent;
using System.Reflection;
using Pitako.Modules.MasterPanel.Application.Abstractions;
using Pitako.Modules.Tenants.Domain;
using SkiaSharp;

namespace Pitako.Api.Services;

/// <summary>
/// Generates a dynamic, store-branded WhatsApp visual menu card (PNG) with options 1..6 and 0 (back to menu),
/// automatically working for every existing and newly provisioned store without extra setup.
/// </summary>
public static class PitakoWhatsAppMenuCardRenderer
{
    private const int Width = 900;
    private const int Height = 960;

    private static readonly Lazy<SKTypeface> RegularTypeface = new(LoadEmbeddedNotoSans, LazyThreadSafetyMode.ExecutionAndPublication);
    private static readonly ConcurrentDictionary<string, byte[]> CachedPngCards = new();

    private static readonly (int Number, string Title, MenuIconKind Icon)[] MenuOptions =
    [
        (1, "Fazer Pedido / Cardápio Digital", MenuIconKind.Cart),
        (2, "Combos & Promoções da Semana", MenuIconKind.Tag),
        (3, "Rastrear meu Pedido", MenuIconKind.StarRoute),
        (4, "Horário, Endereço e Pagamentos (PIX)", MenuIconKind.Clock),
        (5, "Falar com Atendente / Ouvidoria", MenuIconKind.Chat),
        (6, "Encerrar atendimento", MenuIconKind.Exit)
    ];

    private enum MenuIconKind
    {
        Cart,
        Tag,
        StarRoute,
        Clock,
        Chat,
        Exit
    }

    public sealed record VisualTheme(
        SKColor PrimaryDark,
        SKColor PrimaryLight,
        SKColor Accent,
        string HeadlineTagline,
        string SegmentBadge);

    public static async Task<byte[]> RenderStoreMenuCardPngAsync(
        Tenant tenant,
        StoreBrandingSnapshot? branding,
        IGlobalSettingRepository? settingRepo,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tenant);

        var theme = ResolveTheme(tenant.SegmentCode, tenant.TradeName, branding);
        var logoHash = branding?.LogoUrl ?? string.Empty;
        var cacheKey = $"{tenant.Id:N}:{tenant.TradeName}:{tenant.SegmentCode}:{theme.PrimaryDark}:{theme.PrimaryLight}:{theme.Accent}:{logoHash}";
        if (CachedPngCards.TryGetValue(cacheKey, out var cached))
            return cached;

        byte[]? logoBytes = null;
        if (settingRepo is not null && !string.IsNullOrWhiteSpace(branding?.LogoUrl))
        {
            logoBytes = await TryLoadLogoBytesAsync(branding.LogoUrl, tenant.Id, settingRepo, ct);
        }

        var png = RenderPngBytes(tenant.TradeName, theme, logoBytes);
        if (CachedPngCards.Count > 256)
            CachedPngCards.Clear();
        CachedPngCards[cacheKey] = png;
        return png;
    }

    internal static byte[] RenderPngBytes(string tradeName, VisualTheme theme, byte[]? logoBytes = null)
    {
        var safeName = string.IsNullOrWhiteSpace(tradeName) ? "Nossa Loja" : tradeName.Trim();
        var typeface = RegularTypeface.Value;

        using var surface = SKSurface.Create(new SKImageInfo(Width, Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        var canvas = surface.Canvas;
        canvas.Clear(new SKColor(248, 245, 255));

        DrawSubtleBackgroundDecor(canvas, theme);
        DrawHeaderBanner(canvas, typeface, safeName, theme, logoBytes);
        DrawOptionRows(canvas, typeface, theme);
        DrawFooterNotice(canvas, typeface, theme);

        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 95);
        return data.ToArray();
    }

    private static void DrawSubtleBackgroundDecor(SKCanvas canvas, VisualTheme theme)
    {
        using var decoPaint = new SKPaint
        {
            IsAntialias = true,
            Color = theme.PrimaryDark.WithAlpha(16),
            Style = SKPaintStyle.Fill
        };
        canvas.DrawCircle(42, 870, 56, decoPaint);
        canvas.DrawCircle(Width - 36, 900, 72, decoPaint);

        using var splashPaint = new SKPaint
        {
            IsAntialias = true,
            Color = theme.PrimaryDark.WithAlpha(28),
            Style = SKPaintStyle.Fill
        };
        canvas.DrawOval(new SKRect(Width - 65, Height - 95, Width - 18, Height - 48), splashPaint);
        canvas.DrawOval(new SKRect(Width - 98, Height - 52, Width - 58, Height - 20), splashPaint);
    }

    private static void DrawHeaderBanner(
        SKCanvas canvas,
        SKTypeface typeface,
        string storeName,
        VisualTheme theme,
        byte[]? logoBytes)
    {
        var bannerRect = new SKRoundRect(new SKRect(24, 20, Width - 24, 278), 32, 32);

        using var bannerShadow = new SKPaint
        {
            IsAntialias = true,
            Color = theme.PrimaryDark.WithAlpha(55),
            ImageFilter = SKImageFilter.CreateDropShadow(0, 8, 12, 12, theme.PrimaryDark.WithAlpha(55))
        };
        canvas.DrawRoundRect(bannerRect, bannerShadow);

        canvas.Save();
        canvas.ClipRoundRect(bannerRect, SKClipOperation.Intersect, true);

        using (var gradPaint = new SKPaint
        {
            IsAntialias = true,
            Shader = SKShader.CreateLinearGradient(
                new SKPoint(24, 20),
                new SKPoint(Width - 24, 278),
                [theme.PrimaryDark, theme.PrimaryLight],
                [0f, 1f],
                SKShaderTileMode.Clamp)
        })
        {
            canvas.DrawRect(24, 20, Width - 48, 258, gradPaint);
        }

        // Translucent organic highlights inside banner
        using (var orbPaint = new SKPaint { IsAntialias = true, Color = SKColors.White.WithAlpha(22) })
        {
            canvas.DrawCircle(Width - 75, 78, 95, orbPaint);
            canvas.DrawCircle(Width - 150, 245, 70, orbPaint);
            canvas.DrawCircle(135, 250, 82, orbPaint);
        }

        // Store emblem / circular logo frame on the left
        const float logoCx = 148f;
        const float logoCy = 149f;
        const float logoRadius = 86f;

        using (var ringPaint = new SKPaint { IsAntialias = true, Color = SKColors.White.WithAlpha(240) })
        {
            canvas.DrawCircle(logoCx, logoCy, logoRadius, ringPaint);
        }

        var drewRasterLogo = false;
        if (logoBytes is { Length: > 0 })
        {
            try
            {
                using var skImg = SKImage.FromEncodedData(logoBytes);
                if (skImg is not null)
                {
                    canvas.Save();
                    using var clipCircle = new SKPath();
                    clipCircle.AddCircle(logoCx, logoCy, logoRadius - 7f);
                    canvas.ClipPath(clipCircle, SKClipOperation.Intersect, true);

                    var dstRect = FitCoverRect(skImg.Width, skImg.Height, logoCx, logoCy, (logoRadius - 7f) * 2f);
                    using var imgPaint = new SKPaint { IsAntialias = true, FilterQuality = SKFilterQuality.High };
                    canvas.DrawImage(skImg, dstRect, imgPaint);
                    canvas.Restore();
                    drewRasterLogo = true;
                }
            }
            catch
            {
                drewRasterLogo = false;
            }
        }

        if (!drewRasterLogo)
        {
            using var innerBadgePaint = new SKPaint
            {
                IsAntialias = true,
                Shader = SKShader.CreateLinearGradient(
                    new SKPoint(logoCx - 70, logoCy - 70),
                    new SKPoint(logoCx + 70, logoCy + 70),
                    [theme.PrimaryLight, theme.PrimaryDark],
                    (float[]?)null,
                    SKShaderTileMode.Clamp)
            };
            canvas.DrawCircle(logoCx, logoCy, logoRadius - 8f, innerBadgePaint);

            var initials = BuildInitials(storeName);
            using var initPaint = new SKPaint
            {
                IsAntialias = true,
                Typeface = typeface,
                FakeBoldText = true,
                TextSize = 52f,
                Color = theme.Accent,
                TextAlign = SKTextAlign.Center
            };
            canvas.DrawText(initials, logoCx, logoCy + 18f, initPaint);
        }

        // Right-hand copy inside header
        const float textX = 264f;
        using var badgeText = new SKPaint
        {
            IsAntialias = true,
            Typeface = typeface,
            FakeBoldText = true,
            TextSize = 16f,
            Color = theme.Accent
        };
        var clampedName = FitTextToWidth(storeName.ToUpperInvariant(), badgeText, Width - textX - 72f);
        var pillWidth = Math.Max(140f, badgeText.MeasureText(clampedName) + 32f);
        using var pillBg = new SKPaint { IsAntialias = true, Color = SKColors.White.WithAlpha(36) };
        var pillRect = new SKRoundRect(new SKRect(textX, 42, textX + pillWidth, 74), 16, 16);
        canvas.DrawRoundRect(pillRect, pillBg);

        canvas.DrawText(clampedName, textX + 16f, 64f, badgeText);

        using var helloPaint = new SKPaint
        {
            IsAntialias = true,
            Typeface = typeface,
            FakeBoldText = true,
            TextSize = 44f,
            Color = SKColors.White
        };
        canvas.DrawText("Olá! Bem-vindo(a)", textX, 126f, helloPaint);

        using var hookPaint = new SKPaint
        {
            IsAntialias = true,
            Typeface = typeface,
            FakeBoldText = true,
            TextSize = 31f,
            Color = theme.Accent
        };
        var hookLine = FitTextToWidth(theme.HeadlineTagline, hookPaint, Width - textX - 48f);
        canvas.DrawText(hookLine, textX, 174f, hookPaint);

        using var subPaint = new SKPaint
        {
            IsAntialias = true,
            Typeface = typeface,
            FakeBoldText = true,
            TextSize = 25f,
            Color = SKColors.White.WithAlpha(242)
        };
        canvas.DrawText("Escolha uma opção:", textX, 238f, subPaint);

        canvas.Restore();
    }

    private static void DrawOptionRows(SKCanvas canvas, SKTypeface typeface, VisualTheme theme)
    {
        const float startY = 300f;
        const float rowHeight = 84f;
        const float gap = 14f;
        const float left = 28f;
        const float right = Width - 28f;

        using var shadowPaint = new SKPaint
        {
            IsAntialias = true,
            Color = new SKColor(30, 27, 75, 24),
            ImageFilter = SKImageFilter.CreateDropShadow(0, 4, 8, 8, new SKColor(30, 27, 75, 22))
        };
        using var cardPaint = new SKPaint { IsAntialias = true, Color = SKColors.White, Style = SKPaintStyle.Fill };
        using var borderPaint = new SKPaint
        {
            IsAntialias = true,
            Color = theme.PrimaryDark.WithAlpha(42),
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1.6f
        };
        using var badgePaint = new SKPaint { IsAntialias = true, Color = theme.PrimaryDark, Style = SKPaintStyle.Fill };
        using var numPaint = new SKPaint
        {
            IsAntialias = true,
            Typeface = typeface,
            FakeBoldText = true,
            TextSize = 28f,
            Color = SKColors.White,
            TextAlign = SKTextAlign.Center
        };
        using var labelPaint = new SKPaint
        {
            IsAntialias = true,
            Typeface = typeface,
            FakeBoldText = true,
            TextSize = 27f,
            Color = new SKColor(30, 27, 75)
        };
        using var dividerPaint = new SKPaint
        {
            IsAntialias = true,
            Color = new SKColor(226, 232, 240),
            StrokeWidth = 2f
        };
        using var iconPaint = new SKPaint
        {
            IsAntialias = true,
            Color = theme.PrimaryDark,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 3.6f,
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round
        };
        using var iconFillPaint = new SKPaint
        {
            IsAntialias = true,
            Color = theme.PrimaryDark,
            Style = SKPaintStyle.Fill
        };

        for (var i = 0; i < MenuOptions.Length; i++)
        {
            var (num, title, icon) = MenuOptions[i];
            var top = startY + i * (rowHeight + gap);
            var rect = new SKRoundRect(new SKRect(left, top, right, top + rowHeight), 20, 20);

            canvas.DrawRoundRect(rect, shadowPaint);
            canvas.DrawRoundRect(rect, cardPaint);
            canvas.DrawRoundRect(rect, borderPaint);

            var cy = top + rowHeight / 2f;
            canvas.DrawCircle(left + 52f, cy, 25f, badgePaint);
            canvas.DrawText(num.ToString(), left + 52f, cy + 10f, numPaint);

            canvas.DrawLine(left + 96f, top + 18f, left + 96f, top + rowHeight - 18f, dividerPaint);
            DrawVectorIcon(canvas, icon, left + 138f, cy, iconPaint, iconFillPaint, typeface);

            var fittedTitle = FitTextToWidth(title, labelPaint, right - (left + 190f) - 46f);
            canvas.DrawText(fittedTitle, left + 186f, cy + 9f, labelPaint);

            // Right chevron ">"
            using var chev = new SKPath();
            chev.MoveTo(right - 44f, cy - 10f);
            chev.LineTo(right - 31f, cy);
            chev.LineTo(right - 44f, cy + 10f);
            canvas.DrawPath(chev, iconPaint);
        }
    }

    private static void DrawFooterNotice(SKCanvas canvas, SKTypeface typeface, VisualTheme theme)
    {
        const float top = 890f;
        const float height = 50f;
        var rect = new SKRoundRect(new SKRect(28, top, Width - 28, top + height), 25, 25);

        using var bgPaint = new SKPaint { IsAntialias = true, Color = theme.PrimaryDark.WithAlpha(28) };
        canvas.DrawRoundRect(rect, bgPaint);

        var cy = top + height / 2f;
        using var infoCircle = new SKPaint { IsAntialias = true, Color = theme.PrimaryDark };
        canvas.DrawCircle(62f, cy, 15f, infoCircle);

        using var iText = new SKPaint
        {
            IsAntialias = true,
            Typeface = typeface,
            FakeBoldText = true,
            TextSize = 19f,
            Color = SKColors.White,
            TextAlign = SKTextAlign.Center
        };
        canvas.DrawText("i", 62f, cy + 7f, iText);

        using var footerText = new SKPaint
        {
            IsAntialias = true,
            Typeface = typeface,
            FakeBoldText = true,
            TextSize = 23f,
            Color = new SKColor(30, 27, 75)
        };
        canvas.DrawText("Digite 0 a qualquer momento para voltar ao menu.", 94f, cy + 8f, footerText);
    }

    private static void DrawVectorIcon(
        SKCanvas canvas,
        MenuIconKind kind,
        float cx,
        float cy,
        SKPaint stroke,
        SKPaint fill,
        SKTypeface typeface)
    {
        switch (kind)
        {
            case MenuIconKind.Cart:
            {
                using var path = new SKPath();
                path.MoveTo(cx - 18f, cy - 12f);
                path.LineTo(cx - 11f, cy - 12f);
                path.LineTo(cx - 6f, cy + 6f);
                path.LineTo(cx + 15f, cy + 6f);
                path.LineTo(cx + 19f, cy - 6f);
                path.LineTo(cx - 9f, cy - 6f);
                canvas.DrawPath(path, stroke);
                canvas.DrawCircle(cx - 4f, cy + 14f, 3.6f, fill);
                canvas.DrawCircle(cx + 12f, cy + 14f, 3.6f, fill);
                break;
            }
            case MenuIconKind.Tag:
            {
                using var tagPath = new SKPath();
                tagPath.MoveTo(cx - 16f, cy - 14f);
                tagPath.LineTo(cx - 1f, cy - 14f);
                tagPath.LineTo(cx + 17f, cy + 4f);
                tagPath.LineTo(cx + 3f, cy + 18f);
                tagPath.LineTo(cx - 16f, cy - 1f);
                tagPath.Close();
                canvas.DrawPath(tagPath, fill);
                using var pctPaint = new SKPaint
                {
                    IsAntialias = true,
                    Typeface = typeface,
                    FakeBoldText = true,
                    TextSize = 18f,
                    Color = SKColors.White,
                    TextAlign = SKTextAlign.Center
                };
                canvas.DrawText("%", cx - 1f, cy + 6f, pctPaint);
                break;
            }
            case MenuIconKind.StarRoute:
            {
                using var star = new SKPath();
                const float outer = 18f;
                const float inner = 7.5f;
                for (var p = 0; p < 10; p++)
                {
                    var r = p % 2 == 0 ? outer : inner;
                    var angle = (-90 + p * 36) * Math.PI / 180.0;
                    var px = cx + (float)(r * Math.Cos(angle));
                    var py = cy + (float)(r * Math.Sin(angle));
                    if (p == 0) star.MoveTo(px, py);
                    else star.LineTo(px, py);
                }
                star.Close();
                canvas.DrawPath(star, fill);
                break;
            }
            case MenuIconKind.Clock:
            {
                canvas.DrawCircle(cx, cy, 17f, stroke);
                using var hands = new SKPath();
                hands.MoveTo(cx, cy - 10f);
                hands.LineTo(cx, cy);
                hands.LineTo(cx + 8f, cy + 4f);
                canvas.DrawPath(hands, stroke);
                break;
            }
            case MenuIconKind.Chat:
            {
                using var bubble = new SKPath();
                bubble.AddRoundRect(new SKRect(cx - 18f, cy - 14f, cx + 18f, cy + 9f), 8f, 8f);
                canvas.DrawPath(bubble, fill);
                using var tail = new SKPath();
                tail.MoveTo(cx - 8f, cy + 8f);
                tail.LineTo(cx - 14f, cy + 17f);
                tail.LineTo(cx + 1f, cy + 8f);
                tail.Close();
                canvas.DrawPath(tail, fill);
                using var dot = new SKPaint { IsAntialias = true, Color = SKColors.White };
                canvas.DrawCircle(cx - 8f, cy - 2f, 2.6f, dot);
                canvas.DrawCircle(cx, cy - 2f, 2.6f, dot);
                canvas.DrawCircle(cx + 8f, cy - 2f, 2.6f, dot);
                break;
            }
            case MenuIconKind.Exit:
            {
                using var door = new SKPath();
                door.MoveTo(cx + 2f, cy - 15f);
                door.LineTo(cx - 14f, cy - 15f);
                door.LineTo(cx - 14f, cy + 15f);
                door.LineTo(cx + 2f, cy + 15f);
                canvas.DrawPath(door, stroke);
                using var arrow = new SKPath();
                arrow.MoveTo(cx - 4f, cy);
                arrow.LineTo(cx + 16f, cy);
                arrow.MoveTo(cx + 10f, cy - 6f);
                arrow.LineTo(cx + 16f, cy);
                arrow.LineTo(cx + 10f, cy + 6f);
                canvas.DrawPath(arrow, stroke);
                break;
            }
        }
    }

    public static VisualTheme ResolveTheme(string? segmentCode, string tradeName, StoreBrandingSnapshot? branding)
    {
        var seg = (segmentCode ?? string.Empty).Trim().ToLowerInvariant();
        var (defDark, defLight, defAccent, headline, badge) = seg switch
        {
            "acaiteria" => ("#4C1D95", "#7E22CE", "#FACC15", "Bateu vontade de um açaí geladinho?", "AÇAITERIA"),
            "adega" => ("#0F172A", "#0369A1", "#FBBF24", "Bateu sede de bebida trincando?", "ADEGA"),
            "pizzaria" => ("#7F1D1D", "#DC2626", "#FDE047", "Bateu vontade de uma pizza quentinha?", "PIZZARIA"),
            "hamburgueria" => ("#451A03", "#B45309", "#FDE047", "Bateu vontade de um burger artesanal?", "BURGER"),
            "lanchonete" => ("#7C2D12", "#EA580C", "#FEF08A", "Bateu fome? Peça seu lanche agora!", "LANCHES"),
            "sorveteria" => ("#831843", "#DB2777", "#FEF08A", "Bateu vontade de um sorvete cremoso?", "SORVETERIA"),
            "doceria" => ("#881337", "#E11D48", "#FDE68A", "Hora de adoçar seu dia!", "DOCERIA"),
            "padaria" => ("#78350F", "#D97706", "#FEF08A", "Tudo fresquinho esperando por você!", "PADARIA"),
            "pastelaria" => ("#92400E", "#D97706", "#FEF08A", "Pastel sequinho e frito na hora!", "PASTELARIA"),
            "marmitex" => ("#064E3B", "#059669", "#FDE047", "Comida caseira fresquinha pra hoje!", "MARMITEX"),
            "restaurante" => ("#064E3B", "#047857", "#FDE047", $"Que bom ter você na {tradeName}!", "RESTAURANTE"),
            "rotisseria" => ("#7C2D12", "#C2410C", "#FEF08A", "Assados e massas feitos no capricho!", "ROTISSERIA"),
            _ => ("#4C1D95", "#6D28D9", "#FACC15", $"Que bom ter você na {tradeName}!", "LOJA")
        };

        var primary = TryParseHex(branding?.PrimaryColorHex) ?? ParseHexOrDefault(defDark, new SKColor(76, 29, 149));
        var secondary = TryParseHex(branding?.SecondaryColorHex);
        if (secondary is null || secondary.Value == primary)
            secondary = LightenColor(primary, 0.22f);

        var accent = TryParseHex(branding?.AccentColorHex) ?? ParseHexOrDefault(defAccent, new SKColor(253, 224, 71));
        if (Luminance(accent) < 0.72f)
            accent = ParseHexOrDefault(defAccent, new SKColor(253, 224, 71));

        // Keep white header text readable even if a store sets a very bright primary hex
        if (Luminance(primary) > 0.55f)
        {
            primary = DarkenColor(primary, 0.48f);
            secondary = DarkenColor(primary, -0.18f);
        }

        return new VisualTheme(primary, secondary.Value, accent, headline, badge);
    }

    private static async Task<byte[]?> TryLoadLogoBytesAsync(
        string logoUrl,
        Guid tenantId,
        IGlobalSettingRepository settingRepo,
        CancellationToken ct)
    {
        try
        {
            var resolved = await PitakoWhatsAppMediaAndSecurityHelper.ResolveRealImageUrlAsync(
                logoUrl,
                "logo",
                tenantId,
                settingRepo,
                ct);
            if (resolved is null)
                return null;

            if (resolved.SourceKind == "ExternalUrl")
            {
                if (!Pitako.Api.Security.PitakoUriSafetyValidator.TryValidateExternalHttpUri(
                        resolved.Base64OrUrl,
                        allowLocalAddresses: false,
                        out var safeUri,
                        out _) || safeUri is null)
                {
                    return null;
                }

                using var req = new HttpRequestMessage(HttpMethod.Get, safeUri);
                using var resp = await PitakoWhatsAppMediaAndSecurityHelper.GetSharedHttp().SendAsync(req, ct);
                if (!resp.IsSuccessStatusCode)
                    return null;
                return await resp.Content.ReadAsByteArrayAsync(ct);
            }

            return Convert.FromBase64String(resolved.Base64OrUrl);
        }
        catch
        {
            return null;
        }
    }

    private static SKTypeface LoadEmbeddedNotoSans()
    {
        var asm = typeof(PitakoWhatsAppMenuCardRenderer).Assembly;
        var resName = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith("noto-sans-regular.ttf", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(resName))
        {
            using var stream = asm.GetManifestResourceStream(resName);
            if (stream is not null)
            {
                var loaded = SKTypeface.FromStream(stream);
                if (loaded is not null)
                    return loaded;
            }
        }
        return SKTypeface.Default;
    }

    private static SKRect FitCoverRect(int imgW, int imgH, float cx, float cy, float targetSize)
    {
        if (imgW <= 0 || imgH <= 0)
            return new SKRect(cx - targetSize / 2f, cy - targetSize / 2f, cx + targetSize / 2f, cy + targetSize / 2f);

        var scale = Math.Max(targetSize / imgW, targetSize / imgH);
        var drawW = imgW * scale;
        var drawH = imgH * scale;
        return new SKRect(cx - drawW / 2f, cy - drawH / 2f, cx + drawW / 2f, cy + drawH / 2f);
    }

    private static string FitTextToWidth(string text, SKPaint paint, float maxWidth)
    {
        if (paint.MeasureText(text) <= maxWidth)
            return text;

        var candidate = text;
        while (candidate.Length > 4 && paint.MeasureText(candidate + "…") > maxWidth)
            candidate = candidate[..^1].TrimEnd();
        return candidate + "…";
    }

    private static string BuildInitials(string name)
    {
        var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return "PT";
        if (parts.Length == 1) return parts[0][..Math.Min(2, parts[0].Length)].ToUpperInvariant();
        return $"{char.ToUpperInvariant(parts[0][0])}{char.ToUpperInvariant(parts[^1][0])}";
    }

    private static SKColor? TryParseHex(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
            return null;
        return SKColor.TryParse(hex.Trim(), out var parsed) ? parsed : null;
    }

    private static SKColor ParseHexOrDefault(string hex, SKColor fallback) =>
        SKColor.TryParse(hex, out var c) ? c : fallback;

    private static float Luminance(SKColor c) =>
        (0.299f * c.Red + 0.587f * c.Green + 0.114f * c.Blue) / 255f;

    private static SKColor LightenColor(SKColor c, float amount)
    {
        var r = (byte)Math.Clamp(c.Red + (255 - c.Red) * amount, 0, 255);
        var g = (byte)Math.Clamp(c.Green + (255 - c.Green) * amount, 0, 255);
        var b = (byte)Math.Clamp(c.Blue + (255 - c.Blue) * amount, 0, 255);
        return new SKColor(r, g, b);
    }

    private static SKColor DarkenColor(SKColor c, float amount)
    {
        var factor = 1f - amount;
        var r = (byte)Math.Clamp(c.Red * factor, 0, 255);
        var g = (byte)Math.Clamp(c.Green * factor, 0, 255);
        var b = (byte)Math.Clamp(c.Blue * factor, 0, 255);
        return new SKColor(r, g, b);
    }
}
