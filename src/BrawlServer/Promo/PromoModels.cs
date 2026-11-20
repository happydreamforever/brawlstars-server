using System.Collections.Generic;

namespace BrawlServer.Promo
{
    public sealed class PromoOptions
    {
        public string GameKey { get; set; } = "2090-d117-e482-7924";
    }

    /// <summary>Admin-defined promo code. Timestamps are Unix epoch milliseconds.</summary>
    public sealed class PromoCodeConfig
    {
        public string Code { get; set; }
        public bool Active { get; set; } = true;
        public long? StartUtc { get; set; }
        public long? EndUtc { get; set; }
        /// <summary>Maximum total redemptions; 0 = unlimited.</summary>
        public int MaxRedemptions { get; set; }
        /// <summary>When true (default) a player id may redeem a code only once.</summary>
        public bool PerPlayerOnce { get; set; } = true;
        public int Coins { get; set; }
        public int Crystals { get; set; }
        public List<int> UnlockedAvatars { get; set; } = new List<int>();
        public string Note { get; set; }
    }

    public sealed class PromoCodesFile
    {
        public List<PromoCodeConfig> Codes { get; set; } = new List<PromoCodeConfig>();
    }

    public sealed class PromoRedemptionsFile
    {
        public Dictionary<string, List<string>> Redemptions { get; set; } = new Dictionary<string, List<string>>();
    }

    /// <summary>Inbound shape sent by PromoCodeManager (promoCode/playerId/gameKey).</summary>
    public sealed class PromoRedeemRequest
    {
        public string PromoCode { get; set; }
        public string PlayerId { get; set; }
        public string GameKey { get; set; }
    }

    /// <summary>Response shape recovered from global::PromoResponse — the client's
    /// JsonUtility deserializes exactly: success, reward, message, errorCode.</summary>
    public sealed class PromoRedeemResponse
    {
        public bool Success { get; set; }
        public PromoReward Reward { get; set; }
        public string Message { get; set; }
        public string ErrorCode { get; set; }

        public static PromoRedeemResponse Fail(string errorCode, string message)
            => new PromoRedeemResponse { Success = false, ErrorCode = errorCode, Message = message };

        public static PromoRedeemResponse Ok(PromoCodeConfig code)
            => new PromoRedeemResponse
            {
                Success = true,
                Reward = new PromoReward
                {
                    Coins = code.Coins,
                    Crystals = code.Crystals,
                    UnlockedAvatars = code.UnlockedAvatars ?? new List<int>(),
                },
                Message = "Promo code redeemed successfully",
            };
    }

    public sealed class PromoReward
    {
        public int Coins { get; set; }
        public int Crystals { get; set; }
        public List<int> UnlockedAvatars { get; set; } = new List<int>();
    }
}
