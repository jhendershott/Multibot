using System;
using System.Collections.Generic;
using System.Text;

namespace multicorp_bot.Models
{
    public class RoleplayMessage
    {
        public string Role { get; set; } = "";
        public string Content { get; set; } = "";
        public ulong? DiscordUserId { get; set; }
        public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    }
}
