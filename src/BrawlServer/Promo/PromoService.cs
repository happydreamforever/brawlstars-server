using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using BrawlServer.Persistence;

namespace BrawlServer.Promo
{
    /// <summary>Promo redemption state machine implementing every error path the
    /// recovered client can render (ERROR_* codes in PromoCodeManager).</summary>
    public sealed class PromoService
    {
        public const string ErrorPlayerIdRequired = "ERROR_PLAYER_ID_REQUIRED";
        public const string ErrorPromoCodeRequired = "ERROR_PROMO_CODE_REQUIRED";
        public const string ErrorInvalidPromoCode = "ERROR_INVALID_PROMO_CODE";
        public const string ErrorPromoNotActive = "ERROR_PROMO_NOT_ACTIVE";
        public const string ErrorPromoNotStarted = "ERROR_PROMO_NOT_STARTED";
        public const string ErrorPromoExpired = "ERROR_PROMO_EXPIRED";
        public const string ErrorPromoLimitReached = "ERROR_PROMO_LIMIT_REACHED";
        public const string ErrorAlreadyUsed = "ERROR_ALREADY_USED";
        public const string ErrorUnknown = "ERROR_UNKNOWN";

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        };

        private readonly JsonStore _store;
        private readonly PromoOptions _options;
        private readonly object _sync = new object();
        private List<PromoCodeConfig> _codes;
        private Dictionary<string, List<string>> _redemptions;

        public PromoService(JsonStore store, PromoOptions options)
        {
            _store = store;
            _options = options;
            _codes = store.Load<PromoCodesFile>("promo_codes.json", SeedCodes).Codes;
            _redemptions = store.Load<PromoRedemptionsFile>("promo_redemptions.json", () => new PromoRedemptionsFile()).Redemptions;
        }

        private static PromoCodesFile SeedCodes()
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            return new PromoCodesFile
            {
                Codes = new List<PromoCodeConfig>
                {
                    new PromoCodeConfig { Code = "BRAWL2026", Coins = 5000, Crystals = 200, Note = "launch code" },
                    new PromoCodeConfig { Code = "WELCOME", Coins = 1000, Crystals = 50, UnlockedAvatars = new List<int> { 3, 7 }, Note = "first-time players" },
                    new PromoCodeConfig
                    {
                        Code = "SEASON-OPENER",
                        StartUtc = now,
                        EndUtc = now + 30L * 24 * 60 * 60 * 1000,
                        MaxRedemptions = 1000,
                        Coins = 2500,
                        Crystals = 100,
                        Note = "windowed code, limited"
                    },
                    new PromoCodeConfig { Code = "LIMITED-ONE", MaxRedemptions = 1, Coins = 9999, Note = "single redemption total" },
                    new PromoCodeConfig { Code = "EXPIRED-OLD", EndUtc = now - 24L * 60 * 60 * 1000, Coins = 500, Note = "already expired" },
                    new PromoCodeConfig { Code = "NOT-YET", StartUtc = now + 365L * 24 * 60 * 60 * 1000, Coins = 500, Note = "not started" },
                    new PromoCodeConfig { Code = "DISABLED-ONE", Active = false, Coins = 500, Note = "admin disabled" },
                }
            };
        }

        public string Redeem(string requestBody)
        {
            PromoRedeemRequest request;
            try { request = JsonSerializer.Deserialize<PromoRedeemRequest>(requestBody ?? "", JsonOptions); }
            catch { request = null; }

            if (request == null)
                return Json(JsonSerializer.Serialize(PromoRedeemResponse.Fail(ErrorUnknown, "Malformed request body."), JsonOptions));

            string playerId = (request.PlayerId ?? string.Empty).Trim();
            string code = (request.PromoCode ?? string.Empty).Trim().ToUpperInvariant();

            if (string.IsNullOrEmpty(playerId))
                return Json(FailResponse(ErrorPlayerIdRequired, "playerId is required"));
            if (string.IsNullOrEmpty(code))
                return Json(FailResponse(ErrorPromoCodeRequired, "promoCode is required"));
            if (!string.Equals(request.GameKey ?? string.Empty, _options.GameKey, StringComparison.Ordinal))
                return Json(FailResponse(ErrorUnknown, "invalid gameKey"));

            lock (_sync)
            {
                var match = _codes.FirstOrDefault(c => string.Equals((c.Code ?? "").Trim(), code, StringComparison.OrdinalIgnoreCase));
                if (match == null)
                    return Json(FailResponse(ErrorInvalidPromoCode, "Unknown promo code: " + code));

                long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                if (!match.Active)
                    return Json(FailResponse(ErrorPromoNotActive, "This promo code is not active"));
                if (match.StartUtc.HasValue && now < match.StartUtc.Value)
                    return Json(FailResponse(ErrorPromoNotStarted, "This promo code has not started yet"));
                if (match.EndUtc.HasValue && now > match.EndUtc.Value)
                    return Json(FailResponse(ErrorPromoExpired, "This promo code has expired"));
                if (match.MaxRedemptions > 0 && RedemptionCount(match.Code) >= match.MaxRedemptions)
                    return Json(FailResponse(ErrorPromoLimitReached, "Redemption limit reached for this code"));
                if (match.PerPlayerOnce && HasRedeemed(match.Code, playerId))
                    return Json(FailResponse(ErrorAlreadyUsed, "You have already used this promo code"));

                RecordRedemption(match.Code, playerId);
                _store.Save("promo_redemptions.json", new PromoRedemptionsFile { Redemptions = _redemptions });
                return Json(PromoRedeemResponse.Ok(match));
            }
        }

        private static string Json(object response) => JsonSerializer.Serialize(response, JsonOptions);
        private static PromoRedeemResponse FailResponse(string code, string message) => PromoRedeemResponse.Fail(code, message);

        private int RedemptionCount(string code)
        {
            return _redemptions.TryGetValue(code, out var players) ? players.Count : 0;
        }

        private bool HasRedeemed(string code, string playerId)
        {
            return _redemptions.TryGetValue(code, out var players) && players.Contains(playerId);
        }

        private void RecordRedemption(string code, string playerId)
        {
            if (!_redemptions.TryGetValue(code, out var players))
            {
                players = new List<string>();
                _redemptions[code] = players;
            }
            players.Add(playerId);
        }

        public void AddOrUpdateCode(string jsonBody)
        {
            var code = JsonSerializer.Deserialize<PromoCodeConfig>(jsonBody ?? "", JsonOptions);
            if (code == null || string.IsNullOrWhiteSpace(code.Code))
                throw new InvalidOperationException("Code is required");

            lock (_sync)
            {
                code.Code = code.Code.Trim().ToUpperInvariant();
                var existing = _codes.FirstOrDefault(c => string.Equals((c.Code ?? "").Trim(), code.Code, StringComparison.OrdinalIgnoreCase));
                if (existing != null) _codes.Remove(existing);
                _codes.Add(code);
                _store.Save("promo_codes.json", new PromoCodesFile { Codes = _codes });
            }
        }

        public string CodesJson()
        {
            lock (_sync)
            {
                return JsonSerializer.Serialize(new PromoCodesFile { Codes = _codes }, JsonOptions);
            }
        }

        public string StatsJson()
        {
            lock (_sync)
            {
                int totalRedemptions = _redemptions.Values.Sum(v => v.Count);
                return JsonSerializer.Serialize(new { codes = _codes.Count, redemptions = totalRedemptions }, JsonOptions);
            }
        }
    }
}
