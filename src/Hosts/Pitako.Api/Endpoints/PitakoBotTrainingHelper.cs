using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Pitako.Api.Services;
using Pitako.Modules.Catalog.Domain;
using Pitako.Modules.Coupons.Domain;
using Pitako.Modules.DeliveryLogistics.Domain;
using Pitako.Modules.MasterPanel.Application.Abstractions;
using Pitako.Modules.MasterPanel.Domain;
using Pitako.Modules.Orders.Domain;
using Pitako.Modules.Tenants.Domain;
using Pitako.Modules.WhatsAppSupport.Application.Abstractions;
using Pitako.Modules.WhatsAppSupport.Domain;

namespace Pitako.Api.Endpoints;

internal sealed record BotTrainingFaqEntry(
    Guid Id,
    string QuestionTitle,
    string KeywordsCsv,
    string AnswerText,
    bool IsActive = true);

internal sealed record BotFeedbackRecord(
    Guid Id,
    string CustomerPhone,
    string CustomerName,
    string MessageText,
    DateTimeOffset CreatedAtUtc,
    string Status = "Pending",
    DateTimeOffset? UpdatedAtUtc = null);

internal sealed class BotTrainingProfileState
{
    public string AssistantPersona { get; set; } = "Amigável e Acolhedor";
    public string AttendantName { get; set; } = "Gustavo";
    public string EmployeeRoleTitle { get; set; } = "Atendente Virtual";
    public string EmployeeDirectives { get; set; } = string.Empty;
    public string WelcomeGreeting { get; set; } = string.Empty;
    public string StoreKnowledgeNotes { get; set; } = string.Empty;
}

internal sealed class WhatsAppQrSessionState
{
    public string SessionId { get; set; } = string.Empty;
    public string QrPayload { get; set; } = string.Empty;
    public string PairingCode { get; set; } = string.Empty;
    public string Status { get; set; } = "Disconnected";
    public string Provider { get; set; } = "SandboxDirectLink";
    public bool BridgeConfigured { get; set; }
    public string? PairedPhone { get; set; }
    public DateTimeOffset? CreatedAtUtc { get; set; }
    public DateTimeOffset? ExpiresAtUtc { get; set; }
}

internal sealed class WhatsAppBridgeConfig
{
    public string BridgeUrl { get; set; } = string.Empty;
    public string InstanceName { get; set; } = string.Empty;
    public string MaskedApiKey { get; set; } = string.Empty;
}

internal sealed record EvolutionConnectOutcome(
    bool Success,
    string? QrCodeText,
    string? QrBase64,
    string? PairingCode,
    bool AlreadyConnected,
    string? ErrorMessage);

internal sealed record BotTrainingBundleDto(
    string AssistantPersona,
    string WelcomeGreeting,
    string StoreKnowledgeNotes,
    IReadOnlyList<BotTrainingFaqEntry> Faqs,
    string EmployeeRoleTitle = "Atendente Virtual",
    string EmployeeDirectives = "",
    string AttendantName = "Gustavo");

internal sealed record BotSmartReplyResult(
    string ReplyText,
    string? MatchedFaqTitle,
    bool UsedTraining,
    bool UsedExternalLlm,
    string AiEngineLabel);

internal sealed record BotModerationResult(
    bool Triggered,
    string Category,
    string NeutralReply,
    bool ShouldCountAsOffensive);

internal sealed record CatalogSyncSummaryDto(
    int CategoriesCount,
    int ProductsCount,
    int ModifierGroupsCount,
    IReadOnlyList<string> CategoryNames,
    DateTimeOffset? LastSyncedAtUtc);

internal static class PitakoBotTrainingHelper
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);
    private static HttpClient SharedHttp => PitakoWhatsAppMediaAndSecurityHelper.GetSharedHttp();
    private static HttpClient BridgeHttp => PitakoWhatsAppMediaAndSecurityHelper.GetBridgeHttp();
    private const int MaxSettingValueLen = 1900;
    public const string GlobalAiSecretSettingKey = "platform.ai_api_key_protected";
    public const string GlobalAiMaskedSettingKey = "platform.ai_api_key_masked";
    public const string GlobalWaBridgeUrlKey = "platform.wa_bridge_url";
    public const string GlobalWaBridgeSecretKey = "platform.wa_bridge_apikey_protected";
    public const string GlobalWaBridgeMaskedKey = "platform.wa_bridge_apikey_masked";
    internal const string EmojiStylePromptRule =
        "Use pouquíssimos emojis nas respostas (no máximo 1 emoji sutil por mensagem, ou nenhum, priorizando texto natural e limpo). Quando usar 1 emoji, escolha apenas algo que combine com o assunto exato da conversa (ex.: comida/cardápio, entrega ou confirmação). NUNCA use corações (❤️, 💜, 💙, 💖 etc.) nem fique mandando emoji em todas as respostas.";

    internal static string NormalizeOutgoingEmojiTone(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        // Remove corações repetitivos preservando quebras de linha e formatação do cardápio/pedido.
        var cleaned = System.Text.RegularExpressions.Regex.Replace(
            text,
            @"(?:❤️|❤|♥️|♥|💜|🧡|💙|💚|💛|🖤|🤍|🤎|💕|💖|💗|💘|💝|💓|💞|💟)\uFE0F?",
            string.Empty);
        cleaned = System.Text.RegularExpressions.Regex.Replace(cleaned, @"[ \t]+(\r?\n)", "$1");
        cleaned = System.Text.RegularExpressions.Regex.Replace(cleaned, @"[ \t]{2,}", " ");
        return cleaned.Trim();
    }

    private sealed record CategoryPresetSpec(
        string RoleTitle,
        string Persona,
        string Emoji,
        string SpecialtyHook,
        string Directives,
        string Notes,
        string SpecialtyFaqTitle,
        string SpecialtyKeywords,
        string SpecialtyAnswer);

    private static readonly IReadOnlyDictionary<string, CategoryPresetSpec> CategoryPresets =
        new Dictionary<string, CategoryPresetSpec>(StringComparer.OrdinalIgnoreCase)
        {
            ["acaiteria"] = new(
                "Vendedor / Consultor de Cardápio",
                "Amigável e Acolhedor",
                "🍧",
                "açaís cremosos, copos 300ml/500ml/700ml e barcas completas",
                "Pergunte o tamanho (300ml, 500ml ou 700ml), sugira acompanhamentos grátis e adicionais premium (Nutella, Morango, Ninho) e conduza para o link do cardápio ou pedido direto com endereço e PIX/Cartão.",
                "Nosso açaí vai super cremoso e gelado! Entregamos em embalagem térmica. Aceitamos PIX na tela, Cartão e Dinheiro com troco.",
                "Tamanhos, Cremes e Adicionais",
                "tamanho, 300ml, 500ml, 700ml, barca, adicional, cobertura, nutella, leite ninho, granola",
                "Temos opções do copo individual à barca família, com acompanhamentos inclusos e adicionais extras! Monte do seu jeito em {MENU_URL} ou diga o tamanho e sabores aqui mesmo."),
            ["adega"] = new(
                "Vendedor / Consultor de Cardápio",
                "Rápido e Direto",
                "🍻",
                "bebidas geladas, combos de destilados, gelo de sabor e tabacaria",
                "Sugira combos com energético/gelo de sabor, confirme se prefere bebida já gelada e conduza rapidamente para o link do cardápio ou pedido direto com endereço e forma de pagamento (PIX/Cartão/Dinheiro).",
                "Bebidas trincando de geladas! Venda de bebidas alcoólicas apenas para maiores de 18 anos. Aceitamos PIX, Cartão e Dinheiro.",
                "Bebidas Geladas, Combos & Gelo",
                "gelada, combo, whisky, vodka, gin, cerveja, heineken, energético, energetico, gelo, carvao, carvão",
                "Temos cervejas, combos completos com energético/refrigerante e gelo! Confira os combos gelados em {MENU_URL} ou me diga o que quer pedir com endereço e pagamento."),
            ["pizzaria"] = new(
                "Atendente Balcão & Delivery",
                "Amigável e Acolhedor",
                "🍕",
                "pizzas artesanais assadas na hora e bordas recheadas",
                "Pergunte o tamanho (Broto, Média, Grande ou Família), se deseja meio a meio (2 sabores) e borda recheada + bebida. Envie o link do cardápio ou feche o pedido no chat com endereço e pagamento.",
                "Massa fresca assada na hora com ingredientes selecionados. Entregas em caixa térmica. Aceitamos PIX, Cartão e Dinheiro.",
                "Pizzas Meia-a-Meia & Borda Recheada",
                "meia, meio a meio, metade, borda, catupiry, cheddar, tamanho, broto, grande, familia",
                "Fazemos pizzas meio-a-meia (2 sabores) e temos bordas recheadas deliciosas! Escolha os sabores e tamanho em {MENU_URL} ou mande aqui os sabores, borda, endereço e pagamento."),
            ["hamburgueria"] = new(
                "Vendedor / Consultor de Cardápio",
                "Vendedor / Sugestivo",
                "🍔",
                "burgers artesanais na chapa, combos com fritas e molhos especiais",
                "Ofereça transformar o lanche em combo com batata frita + bebida, pergunte adicionais (bacon, cheddar extra) e encaminhe o link do cardápio ou anote itens, endereço e pagamento.",
                "Burgers feitos na hora com blend artesanal suculento! Entrega rápida. Aceitamos PIX, Cartão e Dinheiro.",
                "Combos, Batata Frita & Adicionais",
                "combo, batata, fritas, bacon, cheddar, duplo, artesanal, molho, refrigerante",
                "Você pode pedir o burger avulso ou turbinar com Combo (Fritas + Refri) e adicionais extras! Monte em {MENU_URL} ou informe os lanches, endereço e pagamento aqui no WhatsApp."),
            ["lanchonete"] = new(
                "Atendente Balcão & Delivery",
                "Rápido e Direto",
                "🥪",
                "lanches prensados, porções quentinhas, sucos e combos",
                "Ajude a escolher o lanche ou porção, sugira bebida gelada e envie o link do cardápio digital ou feche no chat com endereço e pagamento.",
                "Tudo preparado na hora com entrega ágil e opção de retirada no balcão. Aceitamos PIX, Cartão e Dinheiro.",
                "Lanches, Porções & Bebidas",
                "lanche, xis, x-bacon, x-tudo, cachorro quente, porcao, porção, suco, refrigerante",
                "Preparamos lanches completos, porções e bebidas geladas na hora! Veja todas as opções e preços em {MENU_URL} ou mande seu pedido completo por aqui."),
            ["restaurante"] = new(
                "Garçom Digital",
                "Amigável e Acolhedor",
                "🍽️",
                "pratos executivos, porções da casa, refeições e sobremesas",
                "Apresente os pratos principais e acompanhamentos do dia, pergunte se é entrega ou retirada/salão e envie o link do cardápio ou anote o pedido com endereço e pagamento.",
                "Comida caseira feita no capricho todos os dias! Embalamos tudo bem lacrado e quentinho. PIX, Cartão, Vale/Dinheiro.",
                "Pratos Executivos, Porções & Acompanhamentos",
                "prato, executivo, almoco, almoço, jantar, comida, porcao, porção, sobremesa",
                "Servimos pratos completos, porções generosas e bebidas! Acesse o cardápio atualizado em {MENU_URL} ou escreva aqui seu prato, endereço e pagamento."),
            ["marmitex"] = new(
                "Atendente Balcão & Delivery",
                "Rápido e Direto",
                "🍱",
                "marmitas fresquinhas nos tamanhos P, M e G com cardápio do dia",
                "Pergunte o tamanho da marmita (P, M ou G), mistura escolhida e se deseja adicionar bebida/sobremesa. Envie o link do cardápio ou feche no chat com endereço e PIX/Cartão.",
                "Marmitas montadas na hora com comida fresquinha e bem servida! Entregamos em toda a região com agilidade.",
                "Tamanhos de Marmita & Cardápio do Dia",
                "marmita, marmitex, tamanho, mistura, mistura extra, hoje, cardapio do dia, almoco",
                "Temos marmitex em vários tamanhos e opções de mistura do dia! Escolha sua montagem em {MENU_URL} ou mande aqui tamanho, mistura, endereço e forma de pagamento."),
            ["padaria"] = new(
                "Atendente Virtual",
                "Amigável e Acolhedor",
                "🥐",
                "pães quentinhos, bolos, salgados, cafés e encomendas",
                "Informe sobre pães, bolos, salgados e combos de café; pergunte horário de retirada ou entrega e envie o link do cardápio ou anote o pedido com endereço e pagamento.",
                "Tudo fresquinho com fornadas diárias! Fazemos entregas rápidas e aceitamos encomendas. PIX, Cartão e Dinheiro.",
                "Fornadas, Salgados & Encomendas",
                "pao, pão, bolo, salgado, cafe, café, encomenda, kit festa, misto",
                "Temos pães quentinhos, salgados, bolos e cafés! Veja os itens disponíveis agora em {MENU_URL} ou nos diga o que deseja encomendar/pedir."),
            ["sorveteria"] = new(
                "Vendedor / Consultor de Cardápio",
                "Amigável e Acolhedor",
                "🍨",
                "sorvetes artesanais, potes família, picolés e milkshakes",
                "Pergunte quantas bolas/tamanho do pote, sabores favoritos e coberturas; envie o link do cardápio ou feche no chat com endereço e pagamento.",
                "Sorvetes cremosos enviados em embalagem térmica para chegar geladinho! Aceitamos PIX, Cartão e Dinheiro.",
                "Sabores, Potes & Milkshakes",
                "sorvete, pote, bola, milkshake, picole, picolé, casquinha, cobertura, calda",
                "Temos potes, massas artesanais, milkshakes e acompanhamentos! Escolha seus sabores em {MENU_URL} ou me diga quais deseja com endereço e pagamento."),
            ["pastelaria"] = new(
                "Atendente Balcão & Delivery",
                "Rápido e Direto",
                "🥟",
                "pastéis sequinhos fritos na hora, doces, salgados e caldo de cana",
                "Sugira pastéis tradicionais/especiais + bebida (caldo de cana ou refrigerante) e envie o link do cardápio ou feche no WhatsApp com endereço e pagamento.",
                "Pastel crocante e sequinho frito apenas quando seu pedido entra! PIX, Cartão e Dinheiro.",
                "Pastéis Salgados, Doces & Bebidas",
                "pastel, pasteis, pastéis, frito, queijo, carne, frango, caldo de cana, doce",
                "Todos os pastéis são recheados e fritos na hora! Veja todos os sabores em {MENU_URL} ou mande aqui os sabores, bebida, endereço e pagamento."),
            ["doceria"] = new(
                "Vendedor / Consultor de Cardápio",
                "Amigável e Acolhedor",
                "🍰",
                "bolos no pote, doces gourmet, brigadeiros e kits presente",
                "Ajude a escolher sabores e kits, pergunte se é presente (recado especial) e envie o link do cardápio ou anote pedido, endereço e pagamento.",
                "Doces artesanais feitos diariamente com ingredientes nobres! Aceitamos PIX, Cartão e Dinheiro.",
                "Bolos, Brigadeiros & Encomendas",
                "doce, bolo, brigadeiro, torta, brownie, presente, caixa, cento, encomenda",
                "Temos doces artesanais, fatias de bolo e caixas presentes! Confira as delícias de hoje em {MENU_URL} ou diga o que procura aqui no chat."),
            ["rotisseria"] = new(
                "Atendente Balcão & Delivery",
                "Amigável e Acolhedor",
                "🍗",
                "massas frescas, carnes assadas, frango assado e acompanhamentos",
                "Informe disponibilidade de assados e porções por peso/unidade, confirme horário de entrega ou retirada e envie o link do cardápio ou feche no WhatsApp.",
                "Assados suculentos e massas artesanais prontos para a mesa da família! Aceitamos PIX, Cartão e Dinheiro.",
                "Assados, Massas & Reservas",
                "frango, assado, carne, massa, lasanha, maionese, farofa, domingo, reserva",
                "Preparamos assados, massas e acompanhamentos sob medida para sua família! Confira em {MENU_URL} ou envie seu pedido aqui para reservar/entregar.")
        };

    public static async Task<string> ResolveStoreMenuUrlAsync(
        IGlobalSettingRepository repo,
        IConfiguration? configuration,
        HttpContext? http,
        string? slug,
        CancellationToken ct)
    {
        var safeSlug = string.IsNullOrWhiteSpace(slug) ? "loja" : slug.Trim().ToLowerInvariant();
        string? candidate =
            configuration?["Frontend:PublicBaseUrl"]
            ?? Environment.GetEnvironmentVariable("PITAKO_PUBLIC_WEB_URL");

        if (string.IsNullOrWhiteSpace(candidate))
        {
            var smtpSetting = await repo.FindByKeyAsync("email:smtp", ct);
            if (smtpSetting is not null && !string.IsNullOrWhiteSpace(smtpSetting.Value))
            {
                try
                {
                    using var doc = JsonDocument.Parse(smtpSetting.Value);
                    if (doc.RootElement.TryGetProperty("publicWebBaseUrl", out var pubEl))
                        candidate = pubEl.GetString();
                }
                catch { }
            }
        }

        if (string.IsNullOrWhiteSpace(candidate) && http is not null)
        {
            var originHeader = http.Request.Headers.Origin.FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(originHeader))
                candidate = originHeader;
        }

        if (string.IsNullOrWhiteSpace(candidate))
        {
            var cors = (Environment.GetEnvironmentVariable("CORS_ALLOWED_ORIGINS") ?? string.Empty)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            candidate = cors.FirstOrDefault(u => u.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !u.Contains("localhost", StringComparison.OrdinalIgnoreCase))
                ?? cors.FirstOrDefault();
        }

        if (!string.IsNullOrWhiteSpace(candidate) && Uri.TryCreate(candidate.Trim(), UriKind.Absolute, out var parsedUri)
            && (parsedUri.Scheme == Uri.UriSchemeHttp || parsedUri.Scheme == Uri.UriSchemeHttps))
        {
            var origin = parsedUri.GetLeftPart(UriPartial.Authority).TrimEnd('/');
            return $"{origin}/loja/{safeSlug}";
        }

        return $"https://projeto-pitako.vercel.app/loja/{safeSlug}";
    }

    public static BotTrainingBundleDto BuildDefaultTrainingForSegment(string? segmentCode, string tradeName, string storeMenuUrl)
    {
        var key = (segmentCode ?? string.Empty).Trim().ToLowerInvariant();
        var spec = CategoryPresets.TryGetValue(key, out var matched)
            ? matched
            : new CategoryPresetSpec(
                "Vendedor / Consultor de Cardápio",
                "Amigável e Acolhedor",
                "✨",
                "produtos selecionados com atendimento rápido",
                "Cumprimente o cliente, envie o link do cardápio digital e ofereça ajudar a montar o pedido aqui no WhatsApp informando itens, endereço e pagamento (PIX/Cartão/Dinheiro).",
                "Entregamos com agilidade na região e também temos retirada no balcão. Aceitamos PIX, Cartão e Dinheiro.",
                "Destaques & Promoções do Dia",
                "destaque, promocao, promoção, oferta, novidade, melhor, indica",
                "Temos ótimas opções hoje! Acesse nosso cardápio atualizado em {MENU_URL} ou me diga o que você está procurando que eu te indico.");

        var cleanName = string.IsNullOrWhiteSpace(tradeName) ? "nossa loja" : tradeName.Trim();
        var cleanUrl = string.IsNullOrWhiteSpace(storeMenuUrl) ? "https://projeto-pitako.vercel.app" : storeMenuUrl.Trim();
        var withUrl = (string template) => template.Replace("{MENU_URL}", cleanUrl, StringComparison.Ordinal);

        var greeting = $"Olá! Bem-vindo(a) à {cleanName}! {spec.Emoji} Aqui temos {spec.SpecialtyHook}. Peça direto no cardápio digital: {cleanUrl} ou me mande seu pedido por aqui!";
        if (greeting.Length > 340) greeting = greeting[..340];

        var faqs = new List<BotTrainingFaqEntry>
        {
            new(
                Guid.NewGuid(),
                "Link do Cardápio Digital",
                "cardapio, cardápio, menu, link, catalogo, catálogo, vitrine, site, ver opcoes",
                $"Acesse nosso cardápio oficial atualizado com fotos e preços por aqui: {cleanUrl}?origem=whatsapp — você escolhe tudo rapidinho e finaliza com PIX ou Cartão!",
                true),
            new(
                Guid.NewGuid(),
                "Como Comprar / Pedir pelo WhatsApp",
                "comprar, fazer pedido, quero pedir, pedir pelo zap, encomendar, whatsapp, zap, montar pedido",
                $"Você pode pedir de 2 jeitos: 1) Pelo link rápido {cleanUrl}?origem=whatsapp (com fotos e PIX na tela); ou 2) Me envie aqui: itens/tamanhos + endereço completo (ou retirada) + pagamento (PIX, Cartão ou Dinheiro)!",
                true),
            new(
                Guid.NewGuid(),
                "Taxa de Entrega, Prazo e Rastreio",
                "taxa, frete, entrega, demora, tempo, bairro, rastrear, acompanhar, status",
                $"Fazemos entrega na região e retirada no balcão! Você confere a taxa exata do seu endereço e acompanha seu pedido em tempo real pelo link: {cleanUrl}",
                true),
            new(
                Guid.NewGuid(),
                "Formas de Pagamento & PIX",
                "pix, cartao, cartão, credito, crédito, debito, débito, dinheiro, troco, pagar",
                "Aceitamos PIX automático (Copia e Cola / QR na tela ao fechar pelo link), Cartão Crédito/Débito na entrega e Dinheiro (basta informar se precisa de troco)!",
                true),
            new(
                Guid.NewGuid(),
                spec.SpecialtyFaqTitle,
                spec.SpecialtyKeywords,
                withUrl(spec.SpecialtyAnswer),
                true)
        };

        return new BotTrainingBundleDto(
            spec.Persona,
            greeting,
            spec.Notes,
            faqs,
            spec.RoleTitle,
            spec.Directives,
            "Gustavo");
    }

    public static string ResolveEffectiveAttendantName(
        string? configuredName,
        string? chatAgentName = null,
        string? storeTradeName = null)
    {
        static bool IsPlaceholder(string? raw, string? tradeName)
        {
            if (string.IsNullOrWhiteSpace(raw)) return true;
            var t = raw.Trim();
            if (t.Equals("Atendente", StringComparison.OrdinalIgnoreCase) ||
                t.Equals("Atendimento", StringComparison.OrdinalIgnoreCase) ||
                t.Equals("Atendente Virtual", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            return !string.IsNullOrWhiteSpace(tradeName) &&
                   t.Equals(tradeName.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        if (!IsPlaceholder(configuredName, storeTradeName))
            return configuredName!.Trim();
        if (!IsPlaceholder(chatAgentName, storeTradeName))
            return chatAgentName!.Trim();
        return "Gustavo";
    }

    public static async Task<BotTrainingBundleDto> LoadTrainingAsync(
        IGlobalSettingRepository repo,
        Guid tenantId,
        CancellationToken ct,
        Tenant? tenant = null,
        string? publicMenuUrl = null)
    {
        var profileSetting = await repo.FindByKeyAsync($"wa_train:{tenantId:N}", ct);
        BotTrainingProfileState profile = new();
        if (profileSetting is not null && !string.IsNullOrWhiteSpace(profileSetting.Value))
        {
            try
            {
                profile = JsonSerializer.Deserialize<BotTrainingProfileState>(profileSetting.Value, JsonOpts) ?? new();
            }
            catch { }
        }

        // Também consulta nome configurado no canal/ops para manter consistência entre loja e painel
        string? opsAgentName = null;
        var opsSetting = await repo.FindByKeyAsync($"store_ops:{tenantId:N}", ct);
        if (opsSetting is not null && !string.IsNullOrWhiteSpace(opsSetting.Value))
        {
            try
            {
                using var opsDoc = JsonDocument.Parse(opsSetting.Value);
                if (opsDoc.RootElement.TryGetProperty("chatAgentName", out var cn) && cn.ValueKind == JsonValueKind.String)
                    opsAgentName = cn.GetString();
            }
            catch { }
        }

        var effectiveAttendantName = ResolveEffectiveAttendantName(profile.AttendantName, opsAgentName, tenant?.TradeName);

        var faqs = new List<BotTrainingFaqEntry>();
        var faqPrefix = $"wa_faq_chunk:{tenantId:N}:";
        var faqSettings = await repo.ListByPrefixAsync(faqPrefix, ct);
        foreach (var item in faqSettings.OrderBy(s => s.Key))
        {
            try
            {
                var chunk = JsonSerializer.Deserialize<List<BotTrainingFaqEntry>>(item.Value, JsonOpts);
                if (chunk is { Count: > 0 }) faqs.AddRange(chunk);
            }
            catch { }
        }

        if (profileSetting is null && faqs.Count == 0 && tenant is not null)
        {
            var resolvedUrl = string.IsNullOrWhiteSpace(publicMenuUrl) ? $"https://projeto-pitako.vercel.app/loja/{tenant.Slug}" : publicMenuUrl;
            var def = BuildDefaultTrainingForSegment(tenant.SegmentCode, tenant.TradeName, resolvedUrl);
            return def with { AttendantName = effectiveAttendantName };
        }

        return new BotTrainingBundleDto(
            string.IsNullOrWhiteSpace(profile.AssistantPersona) ? "Amigável e Acolhedor" : profile.AssistantPersona,
            profile.WelcomeGreeting,
            profile.StoreKnowledgeNotes,
            faqs,
            string.IsNullOrWhiteSpace(profile.EmployeeRoleTitle) ? "Atendente Virtual" : profile.EmployeeRoleTitle,
            profile.EmployeeDirectives ?? string.Empty,
            effectiveAttendantName);
    }

    public static async Task SaveTrainingAsync(
        IGlobalSettingRepository repo,
        Guid tenantId,
        BotTrainingBundleDto input,
        DateTimeOffset utcNow,
        CancellationToken ct)
    {
        var cleanAttendant = string.IsNullOrWhiteSpace(input.AttendantName) ? "Gustavo" : input.AttendantName.Trim();
        if (cleanAttendant.Length > 60) cleanAttendant = cleanAttendant[..60];

        var profile = new BotTrainingProfileState
        {
            AssistantPersona = string.IsNullOrWhiteSpace(input.AssistantPersona) ? "Amigável e Acolhedor" : input.AssistantPersona.Trim(),
            AttendantName = cleanAttendant,
            EmployeeRoleTitle = string.IsNullOrWhiteSpace(input.EmployeeRoleTitle) ? "Atendente Virtual" : input.EmployeeRoleTitle.Trim(),
            EmployeeDirectives = (input.EmployeeDirectives ?? string.Empty).Trim(),
            WelcomeGreeting = (input.WelcomeGreeting ?? string.Empty).Trim(),
            StoreKnowledgeNotes = (input.StoreKnowledgeNotes ?? string.Empty).Trim()
        };

        if (profile.WelcomeGreeting.Length > 350) profile.WelcomeGreeting = profile.WelcomeGreeting[..350];
        if (profile.StoreKnowledgeNotes.Length > 750) profile.StoreKnowledgeNotes = profile.StoreKnowledgeNotes[..750];
        if (profile.EmployeeDirectives.Length > 550) profile.EmployeeDirectives = profile.EmployeeDirectives[..550];

        await UpsertSettingAsync(repo, $"wa_train:{tenantId:N}", JsonSerializer.Serialize(profile, JsonOpts), $"Treinamento IA tenant {tenantId:N}", utcNow, ct);

        var cleanedFaqs = (input.Faqs ?? [])
            .Where(f => !string.IsNullOrWhiteSpace(f.QuestionTitle) && !string.IsNullOrWhiteSpace(f.AnswerText))
            .Select(f => f with
            {
                Id = f.Id == Guid.Empty ? Guid.NewGuid() : f.Id,
                QuestionTitle = f.QuestionTitle.Trim(),
                KeywordsCsv = (f.KeywordsCsv ?? string.Empty).Trim(),
                AnswerText = f.AnswerText.Trim().Length > 600 ? f.AnswerText.Trim()[..600] : f.AnswerText.Trim()
            })
            .Take(40)
            .ToList();

        var chunks = new List<string>();
        var currentBatch = new List<BotTrainingFaqEntry>();
        foreach (var faq in cleanedFaqs)
        {
            currentBatch.Add(faq);
            var candidate = JsonSerializer.Serialize(currentBatch, JsonOpts);
            if (candidate.Length > MaxSettingValueLen)
            {
                currentBatch.RemoveAt(currentBatch.Count - 1);
                if (currentBatch.Count > 0)
                    chunks.Add(JsonSerializer.Serialize(currentBatch, JsonOpts));
                currentBatch = [faq];
            }
        }
        if (currentBatch.Count > 0)
            chunks.Add(JsonSerializer.Serialize(currentBatch, JsonOpts));

        for (var i = 0; i < Math.Max(chunks.Count, 8); i++)
        {
            var chunkKey = $"wa_faq_chunk:{tenantId:N}:{i:00}";
            var payload = i < chunks.Count ? chunks[i] : "[]";
            if (i < chunks.Count || await repo.FindByKeyAsync(chunkKey, ct) is not null)
                await UpsertSettingAsync(repo, chunkKey, payload, $"FAQ Bot IA #{i + 1}", utcNow, ct);
        }

        await repo.SaveChangesAsync(ct);
    }

    public static async Task SaveEncryptedAiKeyAsync(
        IGlobalSettingRepository repo,
        IWhatsAppSecretProtector protector,
        Guid tenantId,
        string rawApiKey,
        DateTimeOffset utcNow,
        CancellationToken ct)
    {
        var protectedVal = protector.Protect(rawApiKey.Trim());
        var chunks = SplitChunks(protectedVal, 1800);
        await UpsertSettingAsync(repo, $"wa_ai_secret_meta:{tenantId:N}", chunks.Count.ToString(), $"Chave IA loja {tenantId:N}", utcNow, ct);
        for (var i = 0; i < chunks.Count; i++)
            await UpsertSettingAsync(repo, $"wa_ai_secret:{tenantId:N}:{i}", chunks[i], null, utcNow, ct);
        await repo.SaveChangesAsync(ct);
    }

    public static async Task ClearEncryptedAiKeyAsync(
        IGlobalSettingRepository repo,
        Guid tenantId,
        DateTimeOffset utcNow,
        CancellationToken ct)
    {
        await UpsertSettingAsync(repo, $"wa_ai_secret_meta:{tenantId:N}", "0", $"Chave IA loja {tenantId:N} (usa IA Global)", utcNow, ct);
        await repo.SaveChangesAsync(ct);
    }

    public static async Task<bool> HasCustomStoreAiKeyAsync(
        IGlobalSettingRepository repo,
        Guid tenantId,
        CancellationToken ct)
    {
        var meta = await repo.FindByKeyAsync($"wa_ai_secret_meta:{tenantId:N}", ct);
        return meta is not null && int.TryParse(meta.Value, out var count) && count > 0;
    }

    /// <summary>
    /// Carrega em uma única consulta os tenants que possuem chave de IA própria configurada (evita N+1 no Painel Master).
    /// </summary>
    public static async Task<HashSet<Guid>> ListCustomStoreAiTenantIdsAsync(
        IGlobalSettingRepository repo,
        CancellationToken ct)
    {
        const string prefix = "wa_ai_secret_meta:";
        var settings = await repo.ListByPrefixAsync(prefix, ct);
        var result = new HashSet<Guid>();
        foreach (var item in settings)
        {
            if (item.Key.Length <= prefix.Length)
                continue;

            var rawGuid = item.Key[prefix.Length..];
            if (Guid.TryParseExact(rawGuid, "N", out var tenantId) &&
                int.TryParse(item.Value, out var count) &&
                count > 0)
            {
                result.Add(tenantId);
            }
        }
        return result;
    }

    public static async Task<string?> ResolveEffectiveAiKeyAsync(
        IGlobalSettingRepository repo,
        IWhatsAppSecretProtector protector,
        IConfiguration? configuration,
        Guid tenantId,
        CancellationToken ct)
    {
        // 1. Store's own encrypted key (multi-chunk safe)
        var meta = await repo.FindByKeyAsync($"wa_ai_secret_meta:{tenantId:N}", ct);
        if (meta is not null && int.TryParse(meta.Value, out var count) && count > 0)
        {
            var sb = new StringBuilder();
            for (var i = 0; i < count; i++)
            {
                var c = await repo.FindByKeyAsync($"wa_ai_secret:{tenantId:N}:{i}", ct);
                if (c is not null) sb.Append(c.Value);
            }
            if (sb.Length > 0)
            {
                try { return protector.Unprotect(sb.ToString()); } catch { }
            }
        }

        // 2. Global SaaS Platform AI Key (shared automatically with all existing & future stores)
        var globalSetting = await repo.FindByKeyAsync(GlobalAiSecretSettingKey, ct);
        if (globalSetting is not null && !string.IsNullOrWhiteSpace(globalSetting.Value))
        {
            try { return protector.Unprotect(globalSetting.Value); } catch { }
        }

        // 3. Server Environment fallback
        var envKey = configuration?["PITAKO_AI_API_KEY"]
            ?? configuration?["GEMINI_API_KEY"]
            ?? configuration?["OPENAI_API_KEY"]
            ?? Environment.GetEnvironmentVariable("PITAKO_AI_API_KEY")
            ?? Environment.GetEnvironmentVariable("GEMINI_API_KEY")
            ?? Environment.GetEnvironmentVariable("OPENAI_API_KEY");
        return string.IsNullOrWhiteSpace(envKey) ? null : envKey.Trim();
    }

    public static async Task<bool> HasGlobalAiKeyAsync(
        IGlobalSettingRepository repo,
        IConfiguration? configuration,
        CancellationToken ct)
    {
        var globalSetting = await repo.FindByKeyAsync(GlobalAiSecretSettingKey, ct);
        if (globalSetting is not null && !string.IsNullOrWhiteSpace(globalSetting.Value))
            return true;

        var envKey = configuration?["PITAKO_AI_API_KEY"]
            ?? configuration?["GEMINI_API_KEY"]
            ?? configuration?["OPENAI_API_KEY"]
            ?? Environment.GetEnvironmentVariable("PITAKO_AI_API_KEY")
            ?? Environment.GetEnvironmentVariable("GEMINI_API_KEY")
            ?? Environment.GetEnvironmentVariable("OPENAI_API_KEY");
        return !string.IsNullOrWhiteSpace(envKey);
    }

    public static async Task<WhatsAppQrSessionState?> LoadQrSessionAsync(
        IGlobalSettingRepository repo,
        Guid tenantId,
        CancellationToken ct)
    {
        var s = await repo.FindByKeyAsync($"wa_qr:{tenantId:N}", ct);
        if (s is null || string.IsNullOrWhiteSpace(s.Value)) return null;
        try { return JsonSerializer.Deserialize<WhatsAppQrSessionState>(s.Value, JsonOpts); }
        catch { return null; }
    }

    public static async Task SaveQrSessionAsync(
        IGlobalSettingRepository repo,
        Guid tenantId,
        WhatsAppQrSessionState qrState,
        DateTimeOffset utcNow,
        CancellationToken ct)
    {
        await UpsertSettingAsync(repo, $"wa_qr:{tenantId:N}", JsonSerializer.Serialize(qrState, JsonOpts), $"Sessão QR WhatsApp tenant {tenantId:N}", utcNow, ct);
        await repo.SaveChangesAsync(ct);
    }

    public static async Task<(WhatsAppBridgeConfig Config, string? ApiKey, bool FromGlobalEnv)> LoadBridgeConfigAsync(
        IGlobalSettingRepository repo,
        IWhatsAppSecretProtector protector,
        IConfiguration? configuration,
        Guid tenantId,
        string? defaultSlug,
        CancellationToken ct)
    {
        var metaSetting = await repo.FindByKeyAsync($"wa_bridge:{tenantId:N}", ct);
        WhatsAppBridgeConfig cfg = new() { InstanceName = string.IsNullOrWhiteSpace(defaultSlug) ? $"pitako-{tenantId:N}"[..16] : defaultSlug.Trim() };
        if (metaSetting is not null && !string.IsNullOrWhiteSpace(metaSetting.Value))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<WhatsAppBridgeConfig>(metaSetting.Value, JsonOpts);
                if (parsed is not null)
                    cfg = parsed;
            }
            catch { }
        }

        string? decryptedKey = null;
        var secretSetting = await repo.FindByKeyAsync($"wa_bridge_secret:{tenantId:N}", ct);
        if (secretSetting is not null && !string.IsNullOrWhiteSpace(secretSetting.Value))
        {
            try { decryptedKey = protector.Unprotect(secretSetting.Value); } catch { }
        }

        if (!string.IsNullOrWhiteSpace(cfg.BridgeUrl) && !string.IsNullOrWhiteSpace(decryptedKey))
            return (cfg, decryptedKey, false);

        // 2. Global WhatsApp Bridge configured in Master Panel (shared with all existing & future stores)
        var globalUrl = (await repo.FindByKeyAsync(GlobalWaBridgeUrlKey, ct))?.Value;
        var globalSecret = (await repo.FindByKeyAsync(GlobalWaBridgeSecretKey, ct))?.Value;
        var globalMasked = (await repo.FindByKeyAsync(GlobalWaBridgeMaskedKey, ct))?.Value;
        if (!string.IsNullOrWhiteSpace(globalUrl) && !string.IsNullOrWhiteSpace(globalSecret))
        {
            try
            {
                var unprotectedGlobalKey = protector.Unprotect(globalSecret);
                var inst = string.IsNullOrWhiteSpace(cfg.InstanceName) ? (defaultSlug ?? tenantId.ToString("N")[..10]) : cfg.InstanceName;
                return (new WhatsAppBridgeConfig
                {
                    BridgeUrl = globalUrl.Trim().TrimEnd('/'),
                    InstanceName = inst,
                    MaskedApiKey = !string.IsNullOrWhiteSpace(globalMasked)
                        ? globalMasked
                        : (unprotectedGlobalKey.Length <= 8 ? "****" : $"{unprotectedGlobalKey[..4]}****{unprotectedGlobalKey[^4..]}")
                }, unprotectedGlobalKey.Trim(), true);
            }
            catch { }
        }

        // 3. Server environment fallback
        var envUrl = configuration?["PITAKO_WA_BRIDGE_URL"] ?? Environment.GetEnvironmentVariable("PITAKO_WA_BRIDGE_URL");
        var envKey = configuration?["PITAKO_WA_BRIDGE_APIKEY"] ?? Environment.GetEnvironmentVariable("PITAKO_WA_BRIDGE_APIKEY");
        if (!string.IsNullOrWhiteSpace(envUrl) && !string.IsNullOrWhiteSpace(envKey))
        {
            var inst = string.IsNullOrWhiteSpace(cfg.InstanceName) ? (defaultSlug ?? tenantId.ToString("N")[..10]) : cfg.InstanceName;
            return (new WhatsAppBridgeConfig
            {
                BridgeUrl = envUrl.Trim().TrimEnd('/'),
                InstanceName = inst,
                MaskedApiKey = envKey.Length <= 8 ? "****" : $"{envKey[..4]}****{envKey[^4..]}"
            }, envKey.Trim(), true);
        }

        return (cfg, decryptedKey, false);
    }

    public static async Task SaveBridgeConfigAsync(
        IGlobalSettingRepository repo,
        IWhatsAppSecretProtector protector,
        Guid tenantId,
        string? bridgeUrl,
        string? instanceName,
        string? rawApiKey,
        DateTimeOffset utcNow,
        CancellationToken ct)
    {
        var cleanUrl = (bridgeUrl ?? string.Empty).Trim().TrimEnd('/');
        var cleanInst = (instanceName ?? string.Empty).Trim();
        var prev = await repo.FindByKeyAsync($"wa_bridge:{tenantId:N}", ct);
        WhatsAppBridgeConfig? prevParsed = null;
        if (prev is not null && !string.IsNullOrWhiteSpace(prev.Value))
        {
            try { prevParsed = JsonSerializer.Deserialize<WhatsAppBridgeConfig>(prev.Value, JsonOpts); } catch { }
        }

        var nextMasked = prevParsed?.MaskedApiKey ?? string.Empty;
        if (string.IsNullOrWhiteSpace(cleanUrl))
        {
            await UpsertSettingAsync(repo, $"wa_bridge:{tenantId:N}", JsonSerializer.Serialize(new WhatsAppBridgeConfig(), JsonOpts), "Bridge WhatsApp", utcNow, ct);
            await UpsertSettingAsync(repo, $"wa_bridge_secret:{tenantId:N}", string.Empty, "Bridge API Key", utcNow, ct);
            await repo.SaveChangesAsync(ct);
            return;
        }

        if (!string.IsNullOrWhiteSpace(rawApiKey) && !rawApiKey.Contains('*', StringComparison.Ordinal))
        {
            var cleanKey = rawApiKey.Trim();
            nextMasked = cleanKey.Length <= 8 ? "****" : $"{cleanKey[..4]}****{cleanKey[^4..]}";
            await UpsertSettingAsync(repo, $"wa_bridge_secret:{tenantId:N}", protector.Protect(cleanKey), "Bridge API Key", utcNow, ct);
        }

        var nextCfg = new WhatsAppBridgeConfig
        {
            BridgeUrl = cleanUrl,
            InstanceName = string.IsNullOrWhiteSpace(cleanInst) ? $"pitako-{tenantId:N}"[..16] : cleanInst,
            MaskedApiKey = nextMasked
        };
        await UpsertSettingAsync(repo, $"wa_bridge:{tenantId:N}", JsonSerializer.Serialize(nextCfg, JsonOpts), "Bridge WhatsApp", utcNow, ct);
        await repo.SaveChangesAsync(ct);
    }

    private static (string? QrCode, string? Base64, string? PairingCode, bool Connected) ParseEvolutionQrPayload(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return (null, null, null, false);

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        string? qrCode = null;
        string? base64 = null;
        string? pairingCode = null;
        if (root.TryGetProperty("code", out var cEl) && cEl.ValueKind == JsonValueKind.String) qrCode = cEl.GetString();
        if (root.TryGetProperty("base64", out var bEl) && bEl.ValueKind == JsonValueKind.String) base64 = bEl.GetString();
        if (root.TryGetProperty("pairingCode", out var pEl) && pEl.ValueKind == JsonValueKind.String) pairingCode = pEl.GetString();
        if (root.TryGetProperty("qrcode", out var qObj) && qObj.ValueKind == JsonValueKind.Object)
        {
            if (string.IsNullOrWhiteSpace(qrCode) && qObj.TryGetProperty("code", out var c2) && c2.ValueKind == JsonValueKind.String) qrCode = c2.GetString();
            if (string.IsNullOrWhiteSpace(base64) && qObj.TryGetProperty("base64", out var b2) && b2.ValueKind == JsonValueKind.String) base64 = b2.GetString();
            if (string.IsNullOrWhiteSpace(pairingCode) && qObj.TryGetProperty("pairingCode", out var p2) && p2.ValueKind == JsonValueKind.String) pairingCode = p2.GetString();
        }
        var connected = root.TryGetProperty("instance", out var instEl) &&
            instEl.TryGetProperty("state", out var stEl) &&
            string.Equals(stEl.GetString(), "open", StringComparison.OrdinalIgnoreCase);
        return (qrCode, base64, pairingCode, connected);
    }

    public static async Task EnsureEvolutionWebhookAsync(
        string bridgeUrl,
        string apiKey,
        string instanceName,
        string? webhookUrl,
        CancellationToken ct,
        string? webhookSecret = null)
    {
        if (string.IsNullOrWhiteSpace(bridgeUrl) || string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(instanceName) || string.IsNullOrWhiteSpace(webhookUrl))
            return;

        try
        {
            var baseUrl = bridgeUrl.TrimEnd('/');
            var encodedInst = Uri.EscapeDataString(instanceName.Trim());
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/webhook/set/{encodedInst}");
            req.Headers.TryAddWithoutValidation("apikey", apiKey.Trim());
            var headersObj = string.IsNullOrWhiteSpace(webhookSecret)
                ? null
                : new Dictionary<string, string> { ["X-Webhook-Secret"] = webhookSecret.Trim() };
            var body = new
            {
                webhook = new
                {
                    enabled = true,
                    url = webhookUrl.Trim(),
                    headers = headersObj,
                    webhookByEvents = false,
                    webhookBase64 = false,
                    events = new[] { "MESSAGES_UPSERT", "CONNECTION_UPDATE" }
                }
            };
            req.Content = new StringContent(JsonSerializer.Serialize(body, JsonOpts), Encoding.UTF8, "application/json");
            using var resp = await BridgeHttp.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode)
            {
                // Fallback flat payload shape for older Evolution builds
                using var reqFlat = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/webhook/set/{encodedInst}");
                reqFlat.Headers.TryAddWithoutValidation("apikey", apiKey.Trim());
                reqFlat.Content = new StringContent(JsonSerializer.Serialize(body.webhook, JsonOpts), Encoding.UTF8, "application/json");
                using var _ = await BridgeHttp.SendAsync(reqFlat, ct);
            }
        }
        catch
        {
            // non-fatal best-effort webhook sync
        }
    }

    public static async Task<EvolutionConnectOutcome> CallEvolutionConnectAsync(
        string bridgeUrl,
        string apiKey,
        string instanceName,
        string? webhookUrl,
        CancellationToken ct,
        string? webhookSecret = null)
    {
        try
        {
            var baseUrl = bridgeUrl.TrimEnd('/');
            var encodedInst = Uri.EscapeDataString(instanceName);

            // 1. Try existing instance connect first (also wakes sleeping Render container cleanly)
            using (var initialReq = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/instance/connect/{encodedInst}"))
            {
                initialReq.Headers.TryAddWithoutValidation("apikey", apiKey);
                using var initialResp = await BridgeHttp.SendAsync(initialReq, ct);
                var initialBody = await initialResp.Content.ReadAsStringAsync(ct);
                if (initialResp.IsSuccessStatusCode)
                {
                    var parsed = ParseEvolutionQrPayload(initialBody);
                    if (parsed.Connected || !string.IsNullOrWhiteSpace(parsed.QrCode) || !string.IsNullOrWhiteSpace(parsed.Base64))
                    {
                        await EnsureEvolutionWebhookAsync(baseUrl, apiKey, instanceName, webhookUrl, ct, webhookSecret);
                        return new EvolutionConnectOutcome(true, parsed.QrCode, parsed.Base64, parsed.PairingCode, parsed.Connected, null);
                    }
                }
                else if (initialResp.StatusCode == System.Net.HttpStatusCode.Unauthorized || initialResp.StatusCode == System.Net.HttpStatusCode.Forbidden)
                {
                    return new EvolutionConnectOutcome(false, null, null, null, false, $"API Key da Evolution API inválida ou recusada (HTTP {(int)initialResp.StatusCode}).");
                }
            }

            // 2. Instance doesn't exist yet -> create it with QR & Webhook enabled
            using (var createReq = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/instance/create"))
            {
                createReq.Headers.TryAddWithoutValidation("apikey", apiKey);
                var createWhHeaders = string.IsNullOrWhiteSpace(webhookSecret)
                    ? null
                    : new Dictionary<string, string> { ["X-Webhook-Secret"] = webhookSecret.Trim() };
                var payload = new
                {
                    instanceName,
                    qrcode = true,
                    integration = "WHATSAPP-BAILEYS",
                    webhook = string.IsNullOrWhiteSpace(webhookUrl)
                        ? null
                        : new { url = webhookUrl, headers = createWhHeaders, byEvents = false, base64 = false, events = new[] { "MESSAGES_UPSERT", "CONNECTION_UPDATE" } }
                };
                createReq.Content = new StringContent(JsonSerializer.Serialize(payload, JsonOpts), Encoding.UTF8, "application/json");
                using var createResp = await BridgeHttp.SendAsync(createReq, ct);
                var createBody = await createResp.Content.ReadAsStringAsync(ct);
                if (createResp.IsSuccessStatusCode)
                {
                    var createdQr = ParseEvolutionQrPayload(createBody);
                    if (createdQr.Connected || !string.IsNullOrWhiteSpace(createdQr.QrCode) || !string.IsNullOrWhiteSpace(createdQr.Base64))
                    {
                        return new EvolutionConnectOutcome(true, createdQr.QrCode, createdQr.Base64, createdQr.PairingCode, createdQr.Connected, null);
                    }
                }
            }

            // 3. Poll /instance/connect briefly (up to 3 tries) while Baileys emits the first QR matrix
            for (var attempt = 0; attempt < 3; attempt++)
            {
                if (attempt > 0)
                    await Task.Delay(1500, ct);

                using var connectReq = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/instance/connect/{encodedInst}");
                connectReq.Headers.TryAddWithoutValidation("apikey", apiKey);
                using var resp = await BridgeHttp.SendAsync(connectReq, ct);
                var body = await resp.Content.ReadAsStringAsync(ct);
                if (!resp.IsSuccessStatusCode)
                    return new EvolutionConnectOutcome(false, null, null, null, false, $"Bridge retornou HTTP {(int)resp.StatusCode}: {(body.Length > 180 ? body[..180] : body)}");

                var parsed = ParseEvolutionQrPayload(body);
                if (parsed.Connected || !string.IsNullOrWhiteSpace(parsed.QrCode) || !string.IsNullOrWhiteSpace(parsed.Base64))
                    return new EvolutionConnectOutcome(true, parsed.QrCode, parsed.Base64, parsed.PairingCode, parsed.Connected, null);
            }

            return new EvolutionConnectOutcome(false, null, null, null, false, "A Evolution API acordou, mas ainda está gerando o QR Code. Clique em 'Conectar via QR Code' novamente em 3 segundos.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new EvolutionConnectOutcome(false, null, null, null, false, "A Evolution API demorou mais de 75s para responder. Aguarde 30s e clique em 'Conectar via QR Code' novamente.");
        }
        catch
        {
            return new EvolutionConnectOutcome(false, null, null, null, false, "Não foi possível comunicar com o servidor da Bridge WhatsApp no momento.");
        }
    }

    public static async Task<(bool Connected, string StateLabel)> CheckEvolutionConnectionAsync(
        string bridgeUrl,
        string apiKey,
        string instanceName,
        CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{bridgeUrl.TrimEnd('/')}/instance/connectionState/{Uri.EscapeDataString(instanceName)}");
            req.Headers.TryAddWithoutValidation("apikey", apiKey);
            using var resp = await BridgeHttp.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode)
                return (false, $"HTTP {(int)resp.StatusCode}");

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            var root = doc.RootElement;
            var state = root.TryGetProperty("instance", out var inst) && inst.TryGetProperty("state", out var st)
                ? st.GetString()
                : root.TryGetProperty("state", out var st2) ? st2.GetString() : null;
            var ok = string.Equals(state, "open", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(state, "connected", StringComparison.OrdinalIgnoreCase);
            return (ok, state ?? "close");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public static async Task<(bool Sent, string? Detail)> SendEvolutionTextAsync(
        string bridgeUrl,
        string apiKey,
        string instanceName,
        string phoneOrJid,
        string text,
        CancellationToken ct)
    {
        try
        {
            var rawTarget = (phoneOrJid ?? string.Empty).Trim();
            string targetNumber;
            if (rawTarget.Contains('@', StringComparison.Ordinal))
            {
                targetNumber = rawTarget;
            }
            else
            {
                var digits = new string(rawTarget.Where(char.IsDigit).ToArray());
                if (!digits.StartsWith("55", StringComparison.Ordinal) && digits.Length <= 11)
                    digits = "55" + digits;
                targetNumber = digits;
            }

            using var req = new HttpRequestMessage(HttpMethod.Post, $"{bridgeUrl.TrimEnd('/')}/message/sendText/{Uri.EscapeDataString(instanceName)}");
            req.Headers.TryAddWithoutValidation("apikey", apiKey);
            var payload = new { number = targetNumber, text };
            req.Content = new StringContent(JsonSerializer.Serialize(payload, JsonOpts), Encoding.UTF8, "application/json");
            using var resp = await BridgeHttp.SendAsync(req, ct);
            if (resp.IsSuccessStatusCode)
                return (true, "Enviado via Bridge WhatsApp Web");
            var err = await resp.Content.ReadAsStringAsync(ct);
            return (false, $"Bridge HTTP {(int)resp.StatusCode}: {(err.Length > 150 ? err[..150] : err)}");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public static async Task<List<BotFeedbackRecord>> LoadFeedbacksAsync(
        IGlobalSettingRepository repo,
        Guid tenantId,
        IReadOnlyList<(Guid Id, string CustomerPhone, string MessageText, DateTimeOffset CreatedAtUtc)>? legacyItems,
        CancellationToken ct)
    {
        var items = new List<BotFeedbackRecord>();
        var prefix = $"wa_fb_chunk:{tenantId:N}:";
        var chunkSettings = (await repo.ListByPrefixAsync(prefix, ct))
            .OrderBy(s => s.Key)
            .ToList();

        if (chunkSettings.Count > 0)
        {
            foreach (var s in chunkSettings)
            {
                try
                {
                    var chunk = JsonSerializer.Deserialize<List<BotFeedbackRecord>>(s.Value, JsonOpts);
                    if (chunk is { Count: > 0 }) items.AddRange(chunk);
                }
                catch { }
            }
            return items.OrderByDescending(f => f.CreatedAtUtc).ToList();
        }

        if (legacyItems is { Count: > 0 })
        {
            foreach (var leg in legacyItems)
            {
                items.Add(new BotFeedbackRecord(leg.Id, leg.CustomerPhone, "Cliente", leg.MessageText, leg.CreatedAtUtc, "Pending"));
            }
        }

        return items.OrderByDescending(f => f.CreatedAtUtc).ToList();
    }

    public static async Task SaveFeedbacksAsync(
        IGlobalSettingRepository repo,
        Guid tenantId,
        IReadOnlyList<BotFeedbackRecord> feedbacks,
        DateTimeOffset utcNow,
        CancellationToken ct)
    {
        var normalized = feedbacks
            .OrderByDescending(f => f.CreatedAtUtc)
            .Select(f => f with
            {
                CustomerName = string.IsNullOrWhiteSpace(f.CustomerName) ? "Cliente" : f.CustomerName.Trim(),
                MessageText = f.MessageText.Trim().Length > 350 ? f.MessageText.Trim()[..350] : f.MessageText.Trim(),
                Status = string.IsNullOrWhiteSpace(f.Status) ? "Pending" : f.Status.Trim()
            })
            .Take(80)
            .ToList();

        var chunks = new List<string>();
        var currentBatch = new List<BotFeedbackRecord>();
        foreach (var fb in normalized)
        {
            currentBatch.Add(fb);
            var candidate = JsonSerializer.Serialize(currentBatch, JsonOpts);
            if (candidate.Length > MaxSettingValueLen)
            {
                currentBatch.RemoveAt(currentBatch.Count - 1);
                if (currentBatch.Count > 0) chunks.Add(JsonSerializer.Serialize(currentBatch, JsonOpts));
                currentBatch = [fb];
            }
        }
        if (currentBatch.Count > 0) chunks.Add(JsonSerializer.Serialize(currentBatch, JsonOpts));

        for (var i = 0; i < Math.Max(chunks.Count, 8); i++)
        {
            var chunkKey = $"wa_fb_chunk:{tenantId:N}:{i:00}";
            var payload = i < chunks.Count ? chunks[i] : "[]";
            if (i < chunks.Count || await repo.FindByKeyAsync(chunkKey, ct) is not null)
                await UpsertSettingAsync(repo, chunkKey, payload, $"Ouvidoria WhatsApp #{i + 1}", utcNow, ct);
        }

        await repo.SaveChangesAsync(ct);
    }

    public static string GetBrazilGreeting(DateTimeOffset utcNow)
    {
        var localHour = utcNow.ToOffset(TimeSpan.FromHours(-3)).Hour;
        if (localHour is >= 5 and < 12) return "Bom dia";
        if (localHour is >= 12 and < 18) return "Boa tarde";
        return "Boa noite";
    }

    public static async Task<DateTimeOffset?> LoadCatalogSyncTimestampAsync(
        IGlobalSettingRepository repo,
        Guid tenantId,
        CancellationToken ct)
    {
        var item = await repo.FindByKeyAsync($"wa_catalog_sync:{tenantId:N}", ct);
        if (item is not null && DateTimeOffset.TryParse(item.Value, out var dt))
            return dt;
        return null;
    }

    public static async Task<(BotTrainingBundleDto Training, CatalogSyncSummaryDto Summary)> SyncCatalogToTrainingAsync(
        IGlobalSettingRepository repo,
        Tenant tenant,
        IReadOnlyList<Category> categories,
        IReadOnlyList<Product> activeProducts,
        IReadOnlyList<ModifierGroup> modifierGroups,
        string publicMenuUrl,
        DateTimeOffset utcNow,
        CancellationToken ct)
    {
        var current = await LoadTrainingAsync(repo, tenant.Id, ct, tenant, publicMenuUrl);
        var cleanUrl = string.IsNullOrWhiteSpace(publicMenuUrl)
            ? $"https://projeto-pitako.vercel.app/loja/{tenant.Slug}"
            : publicMenuUrl.TrimEnd('/');
        var menuOriginUrl = $"{cleanUrl}?origem=whatsapp";

        const string SyncFaqTitle = "Categorias & Novidades do Cardápio (Atualizado)";
        var catNames = categories
            .Where(c => !string.IsNullOrWhiteSpace(c.Name))
            .Select(c => c.Name.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var newestProducts = activeProducts
            .Take(8)
            .Select(p => $"{p.Name} (R$ {(p.PromotionalPrice ?? p.BasePrice).Amount:0.00})")
            .ToList();

        var kwTerms = new List<string> { "novidade", "lancamento", "lançamento", "novo", "categorias", "secoes", "seções", "tudo" };
        kwTerms.AddRange(catNames.Take(10));
        kwTerms.AddRange(activeProducts.Take(8).Select(p => p.Name));
        var keywordsCsv = string.Join(", ", kwTerms.Where(k => !string.IsNullOrWhiteSpace(k)).Distinct(StringComparer.OrdinalIgnoreCase));
        if (keywordsCsv.Length > 210) keywordsCsv = keywordsCsv[..210].TrimEnd(',', ' ');

        var catLabel = catNames.Count > 0 ? string.Join(", ", catNames.Take(12)) : "cardápio completo";
        var prodLabel = newestProducts.Count > 0 ? $" Destaques: {string.Join("; ", newestProducts.Take(4))}." : string.Empty;
        var answerText = $"Nosso cardápio está atualizado com {catNames.Count} categoria(s): {catLabel}.{prodLabel} Veja tudo com fotos em: {menuOriginUrl}";
        if (answerText.Length > 470) answerText = answerText[..470];

        var updatedFaqs = current.Faqs
            .Where(f => !string.Equals(f.QuestionTitle, SyncFaqTitle, StringComparison.OrdinalIgnoreCase))
            .ToList();

        updatedFaqs.Insert(0, new BotTrainingFaqEntry(
            Guid.NewGuid(),
            SyncFaqTitle,
            keywordsCsv,
            answerText,
            true));

        var updatedBundle = current with { Faqs = updatedFaqs };
        await SaveTrainingAsync(repo, tenant.Id, updatedBundle, utcNow, ct);
        await UpsertSettingAsync(repo, $"wa_catalog_sync:{tenant.Id:N}", utcNow.ToString("O"), $"Sync catálogo IA {tenant.Slug}", utcNow, ct);
        await repo.SaveChangesAsync(ct);

        var summary = new CatalogSyncSummaryDto(catNames.Count, activeProducts.Count, modifierGroups.Count, catNames, utcNow);
        return (updatedBundle, summary);
    }

    private static readonly HashSet<string> ProfanityTokens = new(StringComparer.Ordinal)
    {
        "porra", "caralho", "krl", "merda", "bosta", "fdp", "puta", "puto", "vadia", "vagabunda",
        "vagabundo", "desgraca", "arrombado", "arrombada", "babaca", "otario", "otaria", "idiota",
        "imbecil", "corno", "pau", "cu", "cuzão", "cuzao", "foda", "foder", "fuder", "vsf", "tnc",
        "pqp", "lixo", "escrot", "escroto", "escrota", "piranha", "cachorra"
    };

    private static readonly string[] ProfanityPhrases =
    [
        "vai se foder", "vai tomar no cu", "filho da puta", "filha da puta", "vai pro inferno",
        "seu lixo", "atendimento lixo", "voce e um lixo"
    ];

    private static readonly HashSet<string> HateSpeechTokens = new(StringComparer.Ordinal)
    {
        "macaco", "macaca", "pretoimundo", "crioulo", "tição", "ticao", "viado", "viadinho",
        "bicha", "sapatão", "sapatao", "traveco", "boiola", "bichona", "baitola", "nigger",
        "nazista", "fascista", "racista", "homofobico", "homofobia", "mongoloide", "retardado"
    };

    private static readonly string[] HateSpeechPhrases =
    [
        "preto sujo", "preto imundo", "coisa de preto", "gente de cor", "volta pra senzala",
        "odeio gay", "odeio gays", "tudo viado", "raça ruim", "raca ruim", "lugar de mulher"
    ];

    private static readonly HashSet<string> PoliticsTokens = new(StringComparer.Ordinal)
    {
        "bolsonaro", "lula", "lulista", "bolsonarista", "petista", "comunista", "esquerdista",
        "direitista", "eleicao", "eleicoes", "eleição", "eleições", "politica", "politico",
        "partido", "impeachment", "stf", "congresso", "senado", "vereador", "prefeito",
        "presidente", "governador", "deputado", "urna", "voto", "pt", "pl", "psol", "psdb"
    };

    private static readonly string[] PoliticsPhrases =
    [
        "faz o l", "fazueli", "fora lula", "fora bolsonaro", "mito 22", "lula 13",
        "esquerda ou direita", "em quem voce vota", "quem voce apoia"
    ];

    public static BotModerationResult EvaluateMessageModeration(
        string? text,
        string tradeName,
        string menuOriginUrl,
        DateTimeOffset utcNow)
    {
        var normalized = NormalizeSearchText(text);
        if (string.IsNullOrWhiteSpace(normalized))
            return new BotModerationResult(false, "None", string.Empty, false);

        var tokens = SplitNormalizedWords(normalized);
        var greeting = GetBrazilGreeting(utcNow);
        var safeName = string.IsNullOrWhiteSpace(tradeName) ? "nossa loja" : tradeName.Trim();

        if (HateSpeechPhrases.Any(normalized.Contains) || tokens.Any(HateSpeechTokens.Contains))
        {
            return new BotModerationResult(
                true,
                "HateSpeech",
                $"{greeting}. Nosso atendimento é pautado pelo respeito a todas as pessoas e não toleramos ofensas ou discriminação. Não daremos continuidade a esse assunto; caso precise fazer um pedido ou consultar nosso cardápio na {safeName}, seguimos à disposição com cordialidade: {menuOriginUrl}",
                true);
        }

        if (ProfanityPhrases.Any(normalized.Contains) || tokens.Any(ProfanityTokens.Contains))
        {
            return new BotModerationResult(
                true,
                "Profanity",
                $"{greeting}. Aqui na {safeName} mantemos o atendimento com respeito e não toleramos ofensas. Quando quiser seguir de forma cordial para eu ajudar no seu pedido, estou à disposição.",
                true);
        }

        if (PoliticsPhrases.Any(normalized.Contains) || tokens.Any(PoliticsTokens.Contains))
        {
            return new BotModerationResult(
                true,
                "Politics",
                $"{greeting}! Nosso canal atende exclusivamente cardápio, pedidos e entregas da {safeName} — não comentamos nem debatemos política ou temas externos. Posso te ajudar com algum produto ou enviar o link do cardápio ({menuOriginUrl})?",
                false);
        }

        return new BotModerationResult(false, "None", string.Empty, false);
    }

    public static string NormalizeSearchText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        var formD = raw.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(formD.Length);
        foreach (var ch in formD)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
                continue;

            sb.Append(char.IsLetterOrDigit(ch) || ch == ' ' ? ch : ' ');
        }

        return sb.ToString();
    }

    private static List<string> SplitNormalizedWords(string normalizedText)
    {
        if (string.IsNullOrWhiteSpace(normalizedText))
            return [];

        return normalizedText
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(MapCommonBrazilianTypo)
            .ToList();
    }

    private static string MapCommonBrazilianTypo(string token) => token switch
    {
        "vc" or "vce" => "voce",
        "pq" => "porque",
        "pfv" or "pfvr" => "porfavor",
        "zap" => "whatsapp",
        "refri" => "refrigerante",
        "piks" or "pics" => "pix",
        "cadapio" or "cardpio" or "cardapo" => "cardapio",
        "ambuguer" or "hamburge" or "hambuguer" or "burger" or "burguer" => "hamburguer",
        "heneken" or "haeneken" or "heineke" => "heineken",
        "nutela" => "nutella",
        "musarela" or "mucarela" or "mussarela" => "mussarela",
        "calabreza" => "calabresa",
        "sujestao" or "sujestoes" or "sugestao" or "sugestoes" or "sugestaoes" => "sugestoes",
        "indika" or "indicacao" or "indikacao" => "indica",
        "recomenda" or "recomendacao" => "recomenda",
        "breja" or "cerva" or "serveja" => "cerveja",
        "uisque" or "whiski" or "wisky" => "whisky",
        "energetiko" => "energetico",
        "carvao" => "carvao",
        _ => token
    };

    public static bool HasWhatsAppOrderClosingSignals(string? text)
    {
        var norm = NormalizeSearchText(text);
        if (string.IsNullOrWhiteSpace(norm)) return false;
        var hasFulfillment = norm.Contains("rua ") || norm.Contains("av ") || norm.Contains("avenida") || norm.Contains("bairro")
            || norm.Contains("entregar") || norm.Contains("retira") || norm.Contains("balcao");
        var hasPayment = norm.Contains("pix") || norm.Contains("cartao") || norm.Contains("credito")
            || norm.Contains("debito") || norm.Contains("dinheiro") || norm.Contains("troco");
        var hasOrderIntent = norm.Contains("quero") || norm.Contains("manda") || norm.Contains("pedir")
            || norm.Contains("fechar") || norm.Contains("pedido") || norm.Any(char.IsDigit);
        return hasOrderIntent && (hasFulfillment || (hasPayment && norm.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 3));
    }

    private static string FormatProductSummary(Product p)
    {
        if (p.Variations.Count > 0)
        {
            var vars = string.Join(" / ", p.Variations.Where(v => v.IsActive).Take(3).Select(v => $"{v.Name}: R$ {v.Price.Amount:0.00}"));
            if (!string.IsNullOrWhiteSpace(vars))
                return $"• {p.Name} ({vars})";
        }
        var effectivePrice = (p.PromotionalPrice ?? p.BasePrice).Amount;
        return p.PromotionalPrice is not null
            ? $"• {p.Name} (de R$ {p.BasePrice.Amount:0.00} por R$ {effectivePrice:0.00})"
            : $"• {p.Name} (R$ {effectivePrice:0.00})";
    }

    private static List<Product> PickDiverseSuggestions(
        IReadOnlyList<Product> activeProducts,
        int takeCount,
        int skipCount = 0)
    {
        if (activeProducts.Count == 0) return [];

        var prioritized = activeProducts
            .OrderByDescending(p => p.PromotionalPrice is not null)
            .ThenByDescending(p => (p.TagsCsv ?? string.Empty).Contains("destaque", StringComparison.OrdinalIgnoreCase) || (p.TagsCsv ?? string.Empty).Contains("combo", StringComparison.OrdinalIgnoreCase))
            .ToList();

        var orderedDiverse = new List<Product>(prioritized.Count);
        var byCategory = prioritized.GroupBy(p => p.CategoryId).Select(g => g.ToList()).ToList();
        var round = 0;
        while (orderedDiverse.Count < prioritized.Count)
        {
            var addedThisRound = false;
            foreach (var bucket in byCategory)
            {
                if (round < bucket.Count)
                {
                    orderedDiverse.Add(bucket[round]);
                    addedThisRound = true;
                }
            }
            if (!addedThisRound) break;
            round++;
        }

        var skipped = orderedDiverse.Skip(skipCount).Take(takeCount).ToList();
        if (skipped.Count == 0)
            skipped = orderedDiverse.Take(takeCount).ToList();
        return skipped;
    }

    private static List<Product> FindMatchingProducts(
        string normalizedText,
        IReadOnlyList<string> words,
        IReadOnlyList<Product> activeProducts,
        IReadOnlyList<Category>? categories)
    {
        var stopWords = new HashSet<string>(StringComparer.Ordinal)
        {
            "quero", "pedir", "comprar", "compra", "fechar", "como", "fazer", "pedido",
            "outra", "coisa", "algo", "mais", "opcoes", "voces", "voce", "tem", "qual",
            "quais", "indica", "sugestoes", "sugere", "recomenda", "para", "pelo",
            "whatsapp", "zap", "mandar", "quanto", "custa", "valor", "preco",
            "entrega", "endereco", "pagamento", "retirada", "finalizar"
        };
        var usefulWords = words.Where(w => w.Length >= 3 && !stopWords.Contains(w)).ToList();
        if (usefulWords.Count == 0) return [];

        var catNamesById = (categories ?? []).ToDictionary(c => c.Id, c => c.Name);
        var usefulQuery = string.Join(' ', usefulWords);
        return activeProducts
            .Where(p =>
                FuzzyTextMatchesKeywords(usefulQuery, usefulWords, p.Name) ||
                (!string.IsNullOrWhiteSpace(p.Description) && usefulWords.Any(w => w.Length >= 4 && FuzzyTextMatchesKeywords(NormalizeSearchText(p.Description), SplitNormalizedWords(NormalizeSearchText(p.Description)), w))) ||
                (catNamesById.TryGetValue(p.CategoryId, out var cName) && FuzzyTextMatchesKeywords(usefulQuery, usefulWords, cName)) ||
                p.Variations.Any(v => FuzzyTextMatchesKeywords(usefulQuery, usefulWords, v.Name)))
            .Take(5)
            .ToList();
    }

    private static bool FuzzyTokenMatches(string candidateWord, string queryWord)
    {
        if (candidateWord == queryWord) return true;
        if (queryWord.Length >= 4 && candidateWord.Contains(queryWord, StringComparison.Ordinal)) return true;
        if (candidateWord.Length >= 4 && queryWord.Contains(candidateWord, StringComparison.Ordinal)) return true;
        if (queryWord.Length < 4 || candidateWord.Length < 4) return false;

        var maxDist = Math.Max(candidateWord.Length, queryWord.Length) >= 7 ? 2 : 1;
        if (Math.Abs(candidateWord.Length - queryWord.Length) > maxDist) return false;
        return ComputeLevenshtein(candidateWord, queryWord) <= maxDist;
    }

    private static bool FuzzyTextMatchesKeywords(string normalizedMessage, IReadOnlyList<string> messageWords, string targetTextOrPhrase)
    {
        var normTarget = NormalizeSearchText(targetTextOrPhrase);
        if (string.IsNullOrWhiteSpace(normTarget)) return false;
        if (normalizedMessage.Contains(normTarget, StringComparison.Ordinal)) return true;

        var targetWords = SplitNormalizedWords(normTarget).Where(w => w.Length >= 3).ToList();
        if (targetWords.Count == 0) return false;

        if (targetWords.Count == 1)
            return messageWords.Any(mw => FuzzyTokenMatches(targetWords[0], mw));

        var hitCount = targetWords.Count(tw => messageWords.Any(mw => FuzzyTokenMatches(tw, mw)));
        return hitCount >= Math.Min(2, targetWords.Count);
    }

    private static bool HasAnyFuzzyWord(IReadOnlyList<string> messageWords, params string[] expectedTokens) =>
        messageWords.Any(mw => expectedTokens.Any(exp => FuzzyTokenMatches(exp, mw)));

    private static int ComputeLevenshtein(string s, string t)
    {
        var n = s.Length;
        var m = t.Length;
        var prev = new int[m + 1];
        var curr = new int[m + 1];
        for (var j = 0; j <= m; j++) prev[j] = j;

        for (var i = 1; i <= n; i++)
        {
            curr[0] = i;
            for (var j = 1; j <= m; j++)
            {
                var cost = s[i - 1] == t[j - 1] ? 0 : 1;
                curr[j] = Math.Min(Math.Min(curr[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
            }
            (prev, curr) = (curr, prev);
        }
        return prev[m];
    }

    public static async Task<BotSmartReplyResult> GenerateAiEmployeeReplyAsync(
        string messageText,
        Tenant tenant,
        bool isOpenNow,
        string statusDetailText,
        IReadOnlyList<Category> categories,
        IReadOnlyList<Product> activeProducts,
        IReadOnlyList<ModifierGroup> modifierGroups,
        DeliveryPolicy? deliveryPolicy,
        IReadOnlyList<Coupon> activeCoupons,
        Order? customerLastOrder,
        BotTrainingBundleDto training,
        IGlobalSettingRepository settingRepo,
        IWhatsAppSecretProtector protector,
        IConfiguration? configuration,
        IReadOnlyList<string>? recentHistoryLines,
        DateTimeOffset utcNow,
        CancellationToken ct,
        string? publicMenuUrl = null)
    {
        var effectiveMenuUrl = string.IsNullOrWhiteSpace(publicMenuUrl)
            ? await ResolveStoreMenuUrlAsync(settingRepo, configuration, null, tenant.Slug, ct)
            : publicMenuUrl;

        var moderation = EvaluateMessageModeration(messageText, tenant.TradeName, $"{effectiveMenuUrl.TrimEnd('/')}?origem=whatsapp", utcNow);
        if (moderation.Triggered)
            return new BotSmartReplyResult(moderation.NeutralReply, $"Moderação Neutra ({moderation.Category})", true, false, "Guardrail Educado (Sem Discussão)");

        var resolvedKey = await ResolveEffectiveAiKeyAsync(settingRepo, protector, configuration, tenant.Id, ct);
        if (!string.IsNullOrWhiteSpace(resolvedKey))
        {
            var systemPrompt = BuildFullStoreEmployeePrompt(
                tenant,
                isOpenNow,
                statusDetailText,
                categories,
                activeProducts,
                modifierGroups,
                deliveryPolicy,
                activeCoupons,
                customerLastOrder,
                training,
                utcNow,
                effectiveMenuUrl);

            var (ok, llmReply, providerLabel) = await TryCallExternalLlmAsync(
                resolvedKey,
                systemPrompt,
                recentHistoryLines ?? [],
                messageText,
                ct);

            if (ok && !string.IsNullOrWhiteSpace(llmReply))
                return new BotSmartReplyResult(llmReply.Trim(), null, true, true, providerLabel);
        }

        // Local Smart Employee Engine with full catalog, sizes, modifiers, freight and order context
        var local = GenerateSmartBotReply(
            messageText,
            tenant,
            isOpenNow,
            statusDetailText,
            activeProducts,
            activeCoupons,
            training,
            utcNow,
            categories,
            modifierGroups,
            deliveryPolicy,
            customerLastOrder,
            effectiveMenuUrl,
            recentHistoryLines is { Count: > 0 });

        return new BotSmartReplyResult(local.ReplyText, local.MatchedFaqTitle, local.UsedTraining, false, "Motor Local (Cardápio Completo)");
    }

    public static string BuildFullStoreEmployeePrompt(
        Tenant tenant,
        bool isOpenNow,
        string statusDetailText,
        IReadOnlyList<Category> categories,
        IReadOnlyList<Product> activeProducts,
        IReadOnlyList<ModifierGroup> modifierGroups,
        DeliveryPolicy? deliveryPolicy,
        IReadOnlyList<Coupon> activeCoupons,
        Order? customerLastOrder,
        BotTrainingBundleDto training,
        DateTimeOffset utcNow,
        string? publicMenuUrl = null)
    {
        var menuUrl = string.IsNullOrWhiteSpace(publicMenuUrl)
            ? $"https://projeto-pitako.vercel.app/loja/{tenant.Slug}"
            : publicMenuUrl.TrimEnd('/');
        var greeting = GetBrazilGreeting(utcNow);
        var catMap = categories.ToDictionary(c => c.Id, c => c.Name);
        var grpMap = modifierGroups.ToDictionary(g => g.Id, g => g);

        var attendantName = ResolveEffectiveAttendantName(training.AttendantName, null, tenant.TradeName);
        var sb = new StringBuilder();
        sb.AppendLine($"Você se chama {attendantName}, é o(a) {training.EmployeeRoleTitle} oficial da loja \"{tenant.TradeName}\" (segmento: {tenant.SegmentCode}).");
        sb.AppendLine($"Tom de voz desejado: {training.AssistantPersona}. Cumprimento atual pelo fuso do Brasil (America/Sao_Paulo): \"{greeting}\".");
        sb.AppendLine("REGRAS ESTRITAS DE CONDUTA:");
        sb.AppendLine("1. Responda APENAS com base nos dados reais deste estabelecimento abaixo. Nunca invente produtos, preços, promoções, combos, descontos, ingredientes, taxas ou prazos.");
        sb.AppendLine($"2. Na primeira mensagem da conversa (sem histórico anterior), cumprimente com \"{greeting}\", apresente-se como {attendantName} da {tenant.TradeName} e pergunte de forma leve e natural como pode ajudar hoje, SEM despejar menu numerado nem cardápio antes de o cliente pedir. Se já existir histórico recente, NÃO repita o cumprimento nem apresente seu nome novamente.");
        sb.AppendLine($"3. Se o cliente pedir o cardápio, responda de forma leve (ex: \"Legal, vou te mandar nosso cardápio!\"), envie as opções reais e o link {menuUrl}?origem=whatsapp e pergunte se ficou com alguma dúvida ou gostaria de pedir.");
        sb.AppendLine("4. Se o cliente perguntar qual é mais barato, em conta, vantajoso ou vale mais a pena, compare os preços reais, combos e promoções abaixo explicando por que compensa, e pergunte qual prefere.");
        sb.AppendLine("5. Se o cliente estiver fechado: converse e tire dúvidas normalmente; envie o cardápio se pedir; mas se tentar fechar pedido, informe de forma natural o horário de abertura e até que horas funciona hoje sem registrar pedido.");
        sb.AppendLine("6. Entenda naturalmente erros de ortografia, digitação, falta de acento e gírias brasileiras sem corrigir nem criticar.");
        sb.AppendLine("7. REGRA ZERO DE DEBATE: Nunca discuta, dê sermão ou responda provocações/palavrões. Em ofensa, responda de forma curta, firme e cordial deixando claro o limite da loja.");
        sb.AppendLine("8. Se o cliente estiver nervoso/alterado, acolha com calma e peça tranquilidade enquanto verifica a situação. Se pedir gerente/responsável ou atendimento humano, diga naturalmente que vai transferir para o nosso gerente.");
        sb.AppendLine($"9. EMOJIS: {EmojiStylePromptRule}");
        if (!string.IsNullOrWhiteSpace(training.WelcomeGreeting))
            sb.AppendLine($"10. Saudação padrão da loja: {training.WelcomeGreeting}");
        if (!string.IsNullOrWhiteSpace(training.EmployeeDirectives))
            sb.AppendLine($"11. Diretrizes específicas desta loja: {training.EmployeeDirectives}");
        if (!string.IsNullOrWhiteSpace(training.StoreKnowledgeNotes))
            sb.AppendLine($"Notas da loja: {training.StoreKnowledgeNotes}");

        sb.AppendLine();
        sb.AppendLine("--- DADOS DA LOJA ---");
        sb.AppendLine($"Status agora: {(isOpenNow ? "ABERTA" : $"FECHADA ({statusDetailText})")}");
        if (!string.IsNullOrWhiteSpace(tenant.Address)) sb.AppendLine($"Endereço: {tenant.Address}");
        if (!string.IsNullOrWhiteSpace(tenant.ContactPhone)) sb.AppendLine($"WhatsApp/Telefone: {tenant.ContactPhone}");

        if (deliveryPolicy is not null)
        {
            var freeText = deliveryPolicy.FreeShippingThreshold is not null
                ? $" | Frete grátis acima de R$ {deliveryPolicy.FreeShippingThreshold.Amount:0.00}"
                : string.Empty;
            sb.AppendLine($"Entrega/Frete: taxa base R$ {deliveryPolicy.BaseFee.Amount:0.00} (modo {deliveryPolicy.CalculationMode}), raio até {deliveryPolicy.MaxRadiusKm} km, prazo estimado {deliveryPolicy.BaseEstimatedMinutes} min, pedido mínimo R$ {deliveryPolicy.MinimumOrderAmount.Amount:0.00}{freeText}.");
        }

        if (activeCoupons.Count > 0)
            sb.AppendLine($"Cupons ativos: {string.Join(", ", activeCoupons.Select(c => c.Code))}.");

        if (customerLastOrder is not null)
            sb.AppendLine($"Último pedido deste cliente: {customerLastOrder.OrderNumber} | Status: {customerLastOrder.Status} | Total: R$ {customerLastOrder.TotalAmount.Amount:0.00} | Rastreio: {menuUrl}?pedido={customerLastOrder.OrderNumber}");

        sb.AppendLine();
        if (categories.Count > 0)
            sb.AppendLine($"--- CATEGORIAS ATIVAS ({categories.Count}) ---\n{string.Join(", ", categories.Select(c => c.Name))}");
        sb.AppendLine("--- CARDÁPIO COMPLETO DA LOJA ---");
        foreach (var prod in activeProducts.Take(120))
        {
            var catName = catMap.TryGetValue(prod.CategoryId, out var cn) ? cn : "Cardápio";
            var priceStr = prod.PromotionalPrice is not null
                ? $"de R$ {prod.BasePrice.Amount:0.00} por R$ {prod.PromotionalPrice.Amount:0.00}"
                : $"R$ {prod.BasePrice.Amount:0.00}";
            sb.Append($"• [{catName}] {prod.Name} ({priceStr})");
            if (!string.IsNullOrWhiteSpace(prod.Description)) sb.Append($" — {prod.Description}");

            if (prod.Variations.Count > 0)
            {
                var varsStr = string.Join(", ", prod.Variations.Where(v => v.IsActive).Select(v => $"{v.Name}: R$ {v.Price.Amount:0.00}"));
                if (!string.IsNullOrWhiteSpace(varsStr)) sb.Append($" | Tamanhos/Opções: {varsStr}");
            }

            if (prod.ModifierLinks.Count > 0)
            {
                var attachedNames = prod.ModifierLinks
                    .Select(l => grpMap.TryGetValue(l.ModifierGroupId, out var g) ? g.Name : null)
                    .Where(n => !string.IsNullOrWhiteSpace(n))
                    .Take(5);
                sb.Append($" | Personalizações: {string.Join(", ", attachedNames)}");
            }
            sb.AppendLine();
        }

        if (modifierGroups.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("--- COMPLEMENTOS / ADICIONAIS DISPONÍVEIS ---");
            foreach (var grp in modifierGroups.Take(30))
            {
                var opts = string.Join(", ", grp.Options.Take(20).Select(o =>
                    o.AdditionalPrice.Amount > 0 ? $"{o.Name} (+R$ {o.AdditionalPrice.Amount:0.00})" : o.Name));
                sb.AppendLine($"• {grp.Name}{(grp.FreeAllowance > 0 ? $" (até {grp.FreeAllowance} inclusos)" : "")}: {opts}");
            }
        }

        if (training.Faqs.Any(f => f.IsActive))
        {
            sb.AppendLine();
            sb.AppendLine("--- FAQS / REGRAS TREINADAS PELO DONO ---");
            foreach (var f in training.Faqs.Where(x => x.IsActive))
                sb.AppendLine($"• {f.QuestionTitle}: {f.AnswerText}");
        }

        return sb.ToString();
    }

    private static async Task<(bool Ok, string? Reply, string ProviderLabel)> TryCallExternalLlmAsync(
        string apiKey,
        string systemPrompt,
        IReadOnlyList<string> recentHistoryLines,
        string customerQuestion,
        CancellationToken ct)
    {
        try
        {
            var cleanKey = apiKey.Trim();
            var candidates = PitakoWhatsAppMediaAndSecurityHelper.ResolveExternalAiProviderCandidates(cleanKey);
            var primary = candidates[0];
            var historyBlock = recentHistoryLines.Count > 0
                ? $"Histórico recente:\n{string.Join("\n", recentHistoryLines.TakeLast(6))}\n\nPergunta atual do cliente: {customerQuestion}"
                : customerQuestion;

            if (primary.Kind == PitakoWhatsAppMediaAndSecurityHelper.ExternalAiProviderKind.AnthropicClaude)
            {
                foreach (var modelId in primary.CandidateModels)
                {
                    using var req = new HttpRequestMessage(HttpMethod.Post, primary.ChatCompletionsUrl);
                    req.Headers.TryAddWithoutValidation("x-api-key", cleanKey);
                    req.Headers.TryAddWithoutValidation("anthropic-version", "2023-06-01");
                    req.Content = new StringContent(JsonSerializer.Serialize(new
                    {
                        model = modelId,
                        max_tokens = 450,
                        temperature = 0.35,
                        system = systemPrompt,
                        messages = new[] { new { role = "user", content = historyBlock } }
                    }), Encoding.UTF8, "application/json");
                    using var res = await SharedHttp.SendAsync(req, ct);
                    if (!res.IsSuccessStatusCode)
                    {
                        if (PitakoWhatsAppMediaAndSecurityHelper.ShouldFallbackGeminiStatus(res.StatusCode)) continue;
                        return (false, null, $"{primary.DisplayName} ({(int)res.StatusCode})");
                    }
                    using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
                    if (doc.RootElement.TryGetProperty("content", out var contArr) &&
                        contArr.ValueKind == JsonValueKind.Array &&
                        contArr.GetArrayLength() > 0 &&
                        contArr[0].TryGetProperty("text", out var txtProp))
                    {
                        var text = txtProp.GetString();
                        if (!string.IsNullOrWhiteSpace(text))
                            return (true, text, $"{primary.DisplayName} ({modelId})");
                    }
                }
                return (false, null, $"{primary.DisplayName} (Erro)");
            }
            else if (primary.Kind != PitakoWhatsAppMediaAndSecurityHelper.ExternalAiProviderKind.Gemini)
            {
                foreach (var spec in candidates)
                {
                    foreach (var modelId in spec.CandidateModels)
                    {
                        var payload = JsonSerializer.Serialize(new
                        {
                            model = modelId,
                            temperature = 0.35,
                            max_tokens = 450,
                            messages = new[]
                            {
                                new { role = "system", content = systemPrompt },
                                new { role = "user", content = historyBlock }
                            }
                        });
                        using var req = PitakoWhatsAppMediaAndSecurityHelper.CreateOpenAiCompatibleChatRequest(spec, cleanKey, payload);
                        using var res = await SharedHttp.SendAsync(req, ct);
                        if (!res.IsSuccessStatusCode)
                        {
                            if (res.StatusCode is System.Net.HttpStatusCode.NotFound
                                or System.Net.HttpStatusCode.BadRequest
                                or System.Net.HttpStatusCode.ServiceUnavailable)
                            {
                                continue;
                            }
                            if (res.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
                                break;
                            return (false, null, $"{spec.DisplayName} ({(int)res.StatusCode})");
                        }

                        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
                        if (doc.RootElement.TryGetProperty("choices", out var choicesArr) &&
                            choicesArr.ValueKind == JsonValueKind.Array &&
                            choicesArr.GetArrayLength() > 0 &&
                            choicesArr[0].TryGetProperty("message", out var msgObj) &&
                            msgObj.TryGetProperty("content", out var msgCont))
                        {
                            var text = msgCont.GetString();
                            if (!string.IsNullOrWhiteSpace(text))
                                return (true, text, $"{spec.DisplayName} ({modelId})");
                        }
                    }
                }
                return (false, null, $"{primary.DisplayName} (Erro)");
            }
            else
            {
                var payloadNoThink = JsonSerializer.Serialize(new
                {
                    systemInstruction = new { parts = new[] { new { text = systemPrompt } } },
                    contents = new[]
                    {
                        new { role = "user", parts = new[] { new { text = historyBlock } } }
                    },
                    generationConfig = new { temperature = 0.65, maxOutputTokens = 1024, thinkingConfig = new { thinkingBudget = 0 } }
                });
                var payloadPlain = JsonSerializer.Serialize(new
                {
                    systemInstruction = new { parts = new[] { new { text = systemPrompt } } },
                    contents = new[]
                    {
                        new { role = "user", parts = new[] { new { text = historyBlock } } }
                    },
                    generationConfig = new { temperature = 0.65, maxOutputTokens = 1024 }
                });

                foreach (var modelId in PitakoWhatsAppMediaAndSecurityHelper.GetGeminiCandidateModels(cleanKey))
                {
                    var preferThinkingZero = PitakoWhatsAppMediaAndSecurityHelper.ShouldUseThinkingBudgetZero(modelId);
                    foreach (var url in PitakoWhatsAppMediaAndSecurityHelper.BuildGeminiGenerateContentUrls(cleanKey, modelId))
                    {
                        using var req = PitakoWhatsAppMediaAndSecurityHelper.CreateGeminiPostRequest(url, cleanKey, preferThinkingZero ? payloadNoThink : payloadPlain);

                        using var res = await SharedHttp.SendAsync(req, ct);
                        var activeRes = res;
                        HttpResponseMessage? retryRes = null;

                        if (preferThinkingZero && res.StatusCode == System.Net.HttpStatusCode.BadRequest)
                        {
                            using var reqRetry = PitakoWhatsAppMediaAndSecurityHelper.CreateGeminiPostRequest(url, cleanKey, payloadPlain);
                            retryRes = await SharedHttp.SendAsync(reqRetry, ct);
                            activeRes = retryRes;
                        }

                        try
                        {
                            if (!activeRes.IsSuccessStatusCode)
                            {
                                if (PitakoWhatsAppMediaAndSecurityHelper.ShouldFallbackGeminiStatus(activeRes.StatusCode))
                                    continue;
                                return (false, null, $"Gemini ({(int)activeRes.StatusCode})");
                            }

                            using var doc = JsonDocument.Parse(await activeRes.Content.ReadAsStringAsync(ct));
                            if (doc.RootElement.TryGetProperty("candidates", out var cands) &&
                                cands.ValueKind == JsonValueKind.Array &&
                                cands.GetArrayLength() > 0 &&
                                cands[0].TryGetProperty("content", out var contEl) &&
                                contEl.TryGetProperty("parts", out var partsEl) &&
                                partsEl.ValueKind == JsonValueKind.Array &&
                                partsEl.GetArrayLength() > 0 &&
                                partsEl[0].TryGetProperty("text", out var gemTxt))
                            {
                                var text = gemTxt.GetString();
                                if (!string.IsNullOrWhiteSpace(text))
                                    return (true, text, $"Google Gemini ({modelId})");
                            }
                        }
                        finally
                        {
                            retryRes?.Dispose();
                        }
                    }
                }
                return (false, null, "Gemini (Erro)");
            }
        }
        catch
        {
            return (false, null, "Fallback Local");
        }
    }

    private const string QuickOptionsMenuBlock =
        "Escolha uma opção (digite o número) ou fale naturalmente comigo:\n" +
        "1️⃣ Fazer Pedido / Cardápio Digital\n" +
        "2️⃣ Combos & Promoções da Semana\n" +
        "3️⃣ Rastrear meu Pedido\n" +
        "4️⃣ Horário, Endereço e Pagamentos (PIX)\n" +
        "5️⃣ Falar com Atendente / Ouvidoria\n" +
        "6️⃣ Encerrar atendimento\n" +
        "ℹ️ Digite *0* a qualquer momento para voltar ao menu.";

    public static (string ReplyText, string? MatchedFaqTitle, bool UsedTraining) GenerateSmartBotReply(
        string messageText,
        Tenant tenant,
        bool isOpenNow,
        string statusDetailText,
        IReadOnlyList<Product> activeProducts,
        IReadOnlyList<Coupon> activeCoupons,
        BotTrainingBundleDto training,
        DateTimeOffset? utcNow = null,
        IReadOnlyList<Category>? categories = null,
        IReadOnlyList<ModifierGroup>? modifierGroups = null,
        DeliveryPolicy? deliveryPolicy = null,
        Order? customerLastOrder = null,
        string? publicMenuUrl = null,
        bool hasConversationHistory = false)
    {
        var now = utcNow ?? DateTimeOffset.UtcNow;
        var timeGreeting = GetBrazilGreeting(now);
        var lead = hasConversationHistory ? string.Empty : $"{timeGreeting}! ";
        var menuUrl = string.IsNullOrWhiteSpace(publicMenuUrl)
            ? $"https://projeto-pitako.vercel.app/loja/{tenant.Slug}"
            : publicMenuUrl.TrimEnd('/');
        var menuOriginUrl = $"{menuUrl}?origem=whatsapp";

        var moderation = EvaluateMessageModeration(messageText, tenant.TradeName, menuOriginUrl, now);
        if (moderation.Triggered)
            return (moderation.NeutralReply, $"Moderação Neutra ({moderation.Category})", true);

        var normalizedText = NormalizeSearchText(messageText);
        var words = SplitNormalizedWords(normalizedText);
        var trimmedRaw = normalizedText.Trim();
        var menuChoice = trimmedRaw switch
        {
            "1" or "opcao 1" or "numero 1" => 1,
            "2" or "opcao 2" or "numero 2" => 2,
            "3" or "opcao 3" or "numero 3" => 3,
            "4" or "opcao 4" or "numero 4" => 4,
            "5" or "opcao 5" or "numero 5" => 5,
            _ => 0
        };

        var matchedProducts = menuChoice == 0
            ? FindMatchingProducts(normalizedText, words, activeProducts, categories)
            : [];

        // 0.1. Explicit Request to see Options Menu ("menu", "opcoes", "ajuda", "inicio")
        if (words.Count <= 3 && HasAnyFuzzyWord(words, "opcoes", "ajuda", "inicio", "comecar") || trimmedRaw is "menu" or "opcoes")
        {
            return ($"{lead}Com certeza! Como posso te ajudar agora na {tenant.TradeName}?\n\n{QuickOptionsMenuBlock}", null, false);
        }

        // 0.5. Cheapest / Most Advantageous / Option 3
        var asksCheapest = menuChoice == 3 || normalizedText.Contains("mais barato") || normalizedText.Contains("mais em conta")
            || normalizedText.Contains("menor preco") || normalizedText.Contains("baratinho")
            || normalizedText.Contains("mais economico") || HasAnyFuzzyWord(words, "barato", "barata", "baratinho", "economico");
        var asksBestValue = menuChoice == 3 || normalizedText.Contains("mais vantajoso") || normalizedText.Contains("vale mais a pena")
            || normalizedText.Contains("vale a pena") || normalizedText.Contains("custo beneficio")
            || normalizedText.Contains("melhor custo") || HasAnyFuzzyWord(words, "vantajoso", "vantajosa", "compensa");

        if ((asksCheapest || asksBestValue) && activeProducts.Count > 0)
        {
            static decimal EffectiveMinPrice(Product p) =>
                p.PromotionalPrice?.Amount
                ?? (p.Variations.Any(v => v.IsActive) ? p.Variations.Where(v => v.IsActive).Min(v => v.Price.Amount) : p.BasePrice.Amount);

            if (asksCheapest && !asksBestValue)
            {
                var cheapest = activeProducts.OrderBy(EffectiveMinPrice).Take(4).ToList();
                var listLines = string.Join("\n", cheapest.Select(FormatProductSummary));
                return ($"{lead}Se a ideia é economizar hoje na {tenant.TradeName}, essas são as opções mais baratas do nosso cardápio:\n{listLines}\n\nQual dessas você mais gostou? 😊 Se quiser, também posso te mostrar combos vantajosos ou mandar o link: {menuOriginUrl}", null, false);
            }

            var bestValue = activeProducts
                .OrderByDescending(p => p.PromotionalPrice is not null ? (p.BasePrice.Amount - p.PromotionalPrice.Amount) : 0m)
                .ThenByDescending(p => (p.TagsCsv ?? "").Contains("combo", StringComparison.OrdinalIgnoreCase) || p.Name.Contains("combo", StringComparison.OrdinalIgnoreCase) || p.Variations.Count > 1)
                .ThenBy(EffectiveMinPrice)
                .Take(4)
                .ToList();
            var valueLines = string.Join("\n", bestValue.Select(p =>
            {
                if (p.PromotionalPrice is not null)
                    return $"• {p.Name} — de R$ {p.BasePrice.Amount:0.00} por R$ {p.PromotionalPrice.Amount:0.00} (economia de R$ {(p.BasePrice.Amount - p.PromotionalPrice.Amount):0.00}!)";
                return FormatProductSummary(p);
            }));
            var extraCheap = menuChoice == 3
                ? $"\n\nMais econômicos a partir de R$ {EffectiveMinPrice(activeProducts.OrderBy(EffectiveMinPrice).First()):0.00}:\n{string.Join("\n", activeProducts.OrderBy(EffectiveMinPrice).Take(3).Select(FormatProductSummary))}"
                : string.Empty;
            return ($"{lead}Pensando em custo-benefício na {tenant.TradeName}, olha o que está compensando mais agora:\n{valueLines}{extraCheap}\n\nE aí, qual desses chamou mais sua atenção? 😊 Se quiser fechar algum deles, é só me dizer qual você escolheu!", null, false);
        }

        // 1. Suggestions / Recommendations / "O que me indica comprar?" / Option 2
        var asksDifferent = normalizedText.Contains("outra coisa") || normalizedText.Contains("outras opcoes")
            || normalizedText.Contains("mais opcoes") || normalizedText.Contains("algo diferente")
            || (words.Count <= 4 && HasAnyFuzzyWord(words, "outro", "outra", "outros", "outras", "diferente"));
        var asksSuggestions = menuChoice == 2 || asksDifferent
            || normalizedText.Contains("o que tem") || normalizedText.Contains("tem o que")
            || normalizedText.Contains("o que vende") || normalizedText.Contains("me indica")
            || normalizedText.Contains("voce indica") || normalizedText.Contains("qual indica")
            || HasAnyFuzzyWord(words, "indica", "indicar", "sugestoes", "sugestao", "sugere", "sugerir", "recomenda", "recomendacao", "destaques", "vendido");

        if (asksSuggestions && matchedProducts.Count == 0)
        {
            var suggested = PickDiverseSuggestions(activeProducts, takeCount: 5, skipCount: asksDifferent ? 4 : 0);
            if (suggested.Count > 0)
            {
                var catLine = categories is { Count: > 1 }
                    ? $"\nCategorias disponíveis: {string.Join(", ", categories.Take(6).Select(c => c.Name))}."
                    : string.Empty;
                var listLines = string.Join("\n", suggested.Select(FormatProductSummary));
                var header = asksDifferent
                    ? $"{lead}Claro! Separei estas outras opções bem legais da {tenant.TradeName} pra você ver:"
                    : $"{lead}Olha o que está saindo bastante e eu super recomendo hoje na {tenant.TradeName}:";
                return ($"{header}\n{listLines}{catLine}\n\nQual desses você mais gostou? 😊 Se quiser ver os **mais baratos** (digite *3*) ou abrir tudo com fotos no cardápio: {menuOriginUrl}", null, false);
            }
        }

        // 1.5. Show Menu directly (Option 1 or "ver cardápio", "mostrar cardápio", "manda o cardápio")
        if (menuChoice == 1
            || normalizedText.Contains("ver cardapio") || normalizedText.Contains("ver o cardapio")
            || normalizedText.Contains("mostrar cardapio") || normalizedText.Contains("mostrar o cardapio")
            || normalizedText.Contains("manda o cardapio") || normalizedText.Contains("mandar o cardapio")
            || normalizedText.Contains("ver menu"))
        {
            var showcase = PickDiverseSuggestions(activeProducts, 7).Select(FormatProductSummary);
            var catLine = categories is { Count: > 1 }
                ? $"\nCategorias: {string.Join(", ", categories.Take(8).Select(c => c.Name))}."
                : string.Empty;
            var highlight = activeProducts.Count > 0 ? $"\nPrincipais opções de hoje:\n{string.Join("\n", showcase)}" : string.Empty;
            return ($"{lead}Aqui está o cardápio da {tenant.TradeName}:{catLine}{highlight}\n\n📲 Para ver tudo completo com fotos e adicionais: {menuOriginUrl}\n\nQual desses você mais gostou? 😊 Se quiser pedir por aqui mesmo (digite *4* para ver um exemplo pronto) ou saber o mais barato (digite *3*), estou por aqui!", null, false);
        }

        // 1.6. Step-by-step tutorial & real example (Option 4 or "exemplo", "passo a passo")
        if (menuChoice == 4
            || normalizedText.Contains("passo a passo") || normalizedText.Contains("nao sei")
            || normalizedText.Contains("como funciona")
            || HasAnyFuzzyWord(words, "exemplo", "exemplos", "ensina"))
        {
            return (FormatWhatsAppBuyTutorial(lead, menuOriginUrl, activeProducts), null, false);
        }

        // 1.7. Option 5 -> Store delivery, payment & hours overview
        if (menuChoice == 5)
        {
            var deliveryTxt = deliveryPolicy is not null
                ? $"• **Entrega:** taxa base R$ {deliveryPolicy.BaseFee.Amount:0.00} (raio até {deliveryPolicy.MaxRadiusKm} km, prazo médio {deliveryPolicy.BaseEstimatedMinutes} min)" +
                  (deliveryPolicy.FreeShippingThreshold is not null ? $" — **Frete Grátis** acima de R$ {deliveryPolicy.FreeShippingThreshold.Amount:0.00}!" : string.Empty)
                : "• **Entrega e Retirada:** consulte sua taxa exata informando o endereço no link ou por aqui.";
            var addrTxt = string.IsNullOrWhiteSpace(tenant.Address) ? string.Empty : $"\n• **Endereço:** {tenant.Address}";
            return ($"{lead}Resumo prático da {tenant.TradeName}:\n• **Status agora:** {(isOpenNow ? "Aberto e atendendo!" : $"Fechado no momento ({statusDetailText})")}{addrTxt}\n{deliveryTxt}\n• **Pagamentos:** PIX (automático no link ou chave), Cartão e Dinheiro (com troco).\n\nQuer fazer seu pedido pelo link {menuOriginUrl} ou mandar os itens aqui pelo WhatsApp?", null, false);
        }

        // 2. Customer sent WhatsApp order closing details (items + address/pickup or payment)
        if (matchedProducts.Count > 0 && HasWhatsAppOrderClosingSignals(messageText))
        {
            var lines = string.Join("\n", matchedProducts.Select(FormatProductSummary));
            if (!isOpenNow)
            {
                return ($"{lead}Vi os itens que você gostou ({string.Join(", ", matchedProducts.Select(p => p.Name))}), mas no momento a {tenant.TradeName} ainda está fechada ({statusDetailText}). Assim que abrirmos, você pode fechar seu pedido aqui comigo ou em {menuOriginUrl}!", null, false);
            }
            var feeNote = deliveryPolicy is not null
                ? $"Taxa base de entrega: R$ {deliveryPolicy.BaseFee.Amount:0.00} (ou grátis na retirada)."
                : "Confirme se será Entrega (com endereço completo) ou Retirada.";
            return ($"{lead}Anotei estes itens da {tenant.TradeName}:\n{lines}\n\n{feeNote}\nPara eu confirmar e mandar seu pedido de verdade para o preparo na cozinha, responda *CONFIRMO* com o endereço completo (ou retirada) e pagamento (PIX, Cartão ou Dinheiro), ou finalize direto em: {menuOriginUrl}", null, true);
        }

        // 3. Direct search for a specific Product / Category mentioned by customer
        if (matchedProducts.Count > 0)
        {
            var lines = string.Join("\n", matchedProducts.Select(FormatProductSummary));
            return ($"{lead}Temos sim! Dá uma olhada nas opções que temos na {tenant.TradeName}:\n{lines}\n\nQual deles você prefere? 😊 Se quiser fechar por aqui, me diga a quantidade, endereço (ou Retirada) e forma de pagamento — ou peça rápido em: {menuOriginUrl}", null, false);
        }

        // 4. Check trained FAQs by accent-free & typo-tolerant keywords or title words
        foreach (var faq in training.Faqs.Where(f => f.IsActive))
        {
            var triggers = (faq.KeywordsCsv ?? string.Empty)
                .Split([',', ';', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(t => t.Length >= 2)
                .ToList();

            var keywordHit = triggers.Any(t => FuzzyTextMatchesKeywords(normalizedText, words, t));
            var titleHit = FuzzyTextMatchesKeywords(normalizedText, words, faq.QuestionTitle);

            if (keywordHit || titleHit)
            {
                return ($"{lead}{faq.AnswerText.Trim()}", faq.QuestionTitle, true);
            }
        }

        // 5. Pure greetings ("oi", "olá", "bom dia", "boa tarde", "tudo bem")
        var greetingTokens = new[] { "oi", "ola", "bom", "boa", "eai", "tudo", "opa", "salve", "hello" };
        if (words.Count is > 0 and <= 4 && words.All(w => greetingTokens.Contains(w) || w is "dia" or "tarde" or "noite" or "bem" or "td" or "blz"))
        {
            var attendantName = ResolveEffectiveAttendantName(training.AttendantName, null, tenant.TradeName);
            var customG = (training.WelcomeGreeting ?? string.Empty).Trim();
            var intro = !string.IsNullOrWhiteSpace(customG)
                ? $"{timeGreeting}! Aqui é o {attendantName}, da {tenant.TradeName}. {customG}\nComo posso te ajudar hoje?"
                : $"{timeGreeting}! Tudo bem? Sou o {attendantName}, da {tenant.TradeName}. Como posso te ajudar hoje?";
            return (intro, null, !string.IsNullOrWhiteSpace(customG));
        }

        // 6. Explicit Link / Cardápio / Site request -> full showcase + link
        if (HasAnyFuzzyWord(words, "link", "cardapio", "menu", "catalogo", "vitrine", "site"))
        {
            var showcase = PickDiverseSuggestions(activeProducts, 6).Select(FormatProductSummary);
            var catLine = categories is { Count: > 1 }
                ? $"\nCategorias: {string.Join(", ", categories.Take(8).Select(c => c.Name))}."
                : string.Empty;
            var highlight = activeProducts.Count > 0 ? $"\nPrincipais opções agora:\n{string.Join("\n", showcase)}" : string.Empty;
            return ($"{lead}Aqui está o cardápio da {tenant.TradeName}:{catLine}{highlight}\n\n📲 Link completo com fotos: {menuOriginUrl}\n\nQual desses você mais gostou? 😊 Se quiser ajuda pra escolher ou um exemplo de pedido aqui no Zap, digite *4*!", null, true);
        }

        // 7. Order tracking query
        if (HasAnyFuzzyWord(words, "status", "cade", "rastrear", "acompanhar")
            && customerLastOrder is not null)
        {
            return ($"{lead}Seu último pedido conosco é o {customerLastOrder.OrderNumber} no valor de R$ {customerLastOrder.TotalAmount.Amount:0.00} e está com status: **{customerLastOrder.Status}**. Você pode acompanhar ao vivo em: {menuUrl}?pedido={customerLastOrder.OrderNumber}", null, true);
        }

        // 8. Step-by-step WhatsApp buy tutorial & real example
        if (normalizedText.Contains("quero pedir") || normalizedText.Contains("fazer pedido") || normalizedText.Contains("pedir pelo whatsapp")
            || normalizedText.Contains("fechar pedido") || normalizedText.Contains("fechar compra")
            || normalizedText.Contains("passo a passo") || normalizedText.Contains("nao sei")
            || HasAnyFuzzyWord(words, "exemplo", "exemplos", "ensina", "comprar", "compra", "encomendar", "finalizar"))
        {
            return (FormatWhatsAppBuyTutorial(lead, menuOriginUrl, activeProducts), null, true);
        }

        // 9. Delivery fee / time
        if (HasAnyFuzzyWord(words, "entrega", "entregam", "taxa", "frete", "demora", "tempo", "motoboy"))
        {
            var policyMsg = deliveryPolicy is not null
                ? $"{lead}Entregamos em um raio de até {deliveryPolicy.MaxRadiusKm} km com tempo médio de {deliveryPolicy.BaseEstimatedMinutes} min. A taxa base é R$ {deliveryPolicy.BaseFee.Amount:0.00}" +
                  (deliveryPolicy.FreeShippingThreshold is not null ? $" e o frete sai GRÁTIS em pedidos acima de R$ {deliveryPolicy.FreeShippingThreshold.Amount:0.00}!" : "!") + $" Você também pode simular pelo seu endereço em: {menuOriginUrl}"
                : $"{lead}Fazemos entregas na região e você confere a taxa exata pelo endereço em {menuOriginUrl} (ou me diga seu bairro/rua por aqui!).";
            if (!string.IsNullOrWhiteSpace(training.StoreKnowledgeNotes))
                policyMsg += $" {training.StoreKnowledgeNotes.Trim()}";
            return (policyMsg, null, !string.IsNullOrWhiteSpace(training.StoreKnowledgeNotes));
        }

        // 10. Payment methods
        if (HasAnyFuzzyWord(words, "pix", "cartao", "credito", "debito", "dinheiro", "pagar", "pagamento", "troco"))
        {
            var payMsg = $"{lead}Aceitamos PIX instantâneo (automático na tela pelo link {menuOriginUrl} ou na entrega), Cartão Crédito/Débito e Dinheiro (basta avisar se precisar de troco).";
            if (!string.IsNullOrWhiteSpace(training.EmployeeDirectives))
                payMsg += $" {training.EmployeeDirectives.Trim()}";
            return (payMsg, null, true);
        }

        // 11. Coupons / Promotions
        if (HasAnyFuzzyWord(words, "cupom", "cupons", "desconto", "promocao", "promo", "oferta"))
        {
            var promos = activeProducts.Where(p => p.PromotionalPrice is not null || (p.TagsCsv ?? "").Contains("promo", StringComparison.OrdinalIgnoreCase)).Take(3).ToList();
            var promoPart = promos.Count > 0 ? $"\nDestaques em oferta:\n{string.Join("\n", promos.Select(FormatProductSummary))}" : "";
            var msg = activeCoupons.Count > 0
                ? $"{lead}Temos o cupom ativo **{activeCoupons[0].Code}** para usar no carrinho em {menuOriginUrl}.{promoPart}"
                : $"{lead}Confira nossas promoções atuais no cardápio da {tenant.TradeName}: {menuOriginUrl}{promoPart}";
            return (msg + "\n\nQual desses você mais gostou?", null, false);
        }

        // 12. Hours / Address
        if (HasAnyFuzzyWord(words, "hora", "horario", "aberto", "aberta", "fechado", "fechada", "funciona", "onde", "endereco", "local"))
        {
            var info = $"{lead}Aqui na {tenant.TradeName} {(isOpenNow ? "estamos abertos agora e atendendo normalmente!" : $"estamos fechados no momento ({statusDetailText}).")} {(string.IsNullOrWhiteSpace(tenant.Address) ? "" : $"Nosso endereço fica em {tenant.Address}.")} Link do cardápio: {menuOriginUrl}";
            if (!string.IsNullOrWhiteSpace(training.StoreKnowledgeNotes))
                info += $" {training.StoreKnowledgeNotes.Trim()}";
            return (info.Trim(), null, !string.IsNullOrWhiteSpace(training.StoreKnowledgeNotes));
        }

        // 13. Modifier / Addon / Topping / Flavor search
        if (modifierGroups is { Count: > 0 } && words.Any(w => w.Length >= 4))
        {
            var matchedMods = modifierGroups
                .SelectMany(g => g.Options.Select(o => (Group: g, Option: o)))
                .Where(x => FuzzyTextMatchesKeywords(normalizedText, words, x.Option.Name) || FuzzyTextMatchesKeywords(normalizedText, words, x.Group.Name))
                .Take(5)
                .ToList();
            if (matchedMods.Count > 0)
            {
                var modList = string.Join(", ", matchedMods.Select(x =>
                    x.Option.AdditionalPrice.Amount > 0
                        ? $"{x.Option.Name} (+R$ {x.Option.AdditionalPrice.Amount:0.00})"
                        : $"{x.Option.Name} ({x.Group.Name})"));
                return ($"{lead}Sim, trabalhamos com: {modList}! Você pode montar do seu jeito em {menuOriginUrl} ou mandar seu pedido completo por aqui.", null, false);
            }
        }

        // 14. Natural fallback with clear Options Menu
        return ($"{lead}Quero ter certeza de te ajudar certinho aqui na {tenant.TradeName}! Pode me contar o que você procura ou escolher uma opção abaixo:\n\n{QuickOptionsMenuBlock}", null, false);
    }

    private static string FormatWhatsAppBuyTutorial(string leadPrefix, string menuOriginUrl, IReadOnlyList<Product> activeProducts)
    {
        var exampleProd = activeProducts.FirstOrDefault();
        var exampleItemText = exampleProd is null
            ? "1x Combo Especial"
            : (exampleProd.Variations.Any(v => v.IsActive)
                ? $"1x {exampleProd.Name} ({exampleProd.Variations.First(v => v.IsActive).Name})"
                : $"1x {exampleProd.Name}");
        return $"{leadPrefix}É bem simples fechar sua compra por aqui! Funciona assim em 3 passinhos:\n\n1️⃣ Escolha o produto e quantidade (para ver fotos e preços completos, acesse {menuOriginUrl})\n2️⃣ Me diga seu **endereço completo** (ou **Retirada no balcão**)\n3️⃣ Informe a forma de pagamento: **PIX**, **Cartão** ou **Dinheiro** (com troco se precisar)\n\n📌 **Exemplo pronto de mensagem para você mandar:**\n👉 \"Quero {exampleItemText}, entregar na Rua Exemplo nº 120 (Centro), pago no PIX\"\n\nQual produto você quer que eu separe pra você agora? 😊";
    }

    private static List<string> SplitChunks(string input, int maxChunkSize)
    {
        var list = new List<string>();
        for (var i = 0; i < input.Length; i += maxChunkSize)
            list.Add(input.Substring(i, Math.Min(maxChunkSize, input.Length - i)));
        return list;
    }

    private static async Task UpsertSettingAsync(
        IGlobalSettingRepository repo,
        string key,
        string value,
        string? description,
        DateTimeOffset utcNow,
        CancellationToken ct)
    {
        var existing = await repo.FindByKeyAsync(key, ct);
        if (existing is null)
        {
            var created = new GlobalPlatformSetting(Guid.NewGuid(), key, value, description, false);
            created.SetCreatedAudit(utcNow);
            await repo.AddAsync(created, ct);
        }
        else
        {
            existing.UpdateValue(value, description);
            existing.SetUpdatedAudit(utcNow);
        }
    }
}
