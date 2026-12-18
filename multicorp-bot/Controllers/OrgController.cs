using DSharpPlus.Entities;
using multicorp_bot.Helpers;
using System;
using System.Linq;

namespace multicorp_bot.Controllers
{
    public class OrgController
    {
        MultiBotDb MultiBotDb;
        public OrgController()
        {
            MultiBotDb = new MultiBotDb();
        }


        public int AddOrg(DiscordGuild guild)
        {
            return GetOrgId(guild);
        }

        public bool isRpOrg(DiscordGuild guild)
        {
            var id = GetOrgId(guild);
            return MultiBotDb.Orgs.Single(x => x.Id == id).IsRp;
        }

        public void UpdateDiscordId(DiscordGuild guild)
        {
            GetOrgId(guild);
        }

        public int GetOrgId(DiscordGuild guild)
        {
            try
            {
                var discordId = guild.Id.ToString();
                var org = MultiBotDb.Orgs
                    .Where(x => x.DiscordId == discordId)
                    .OrderBy(x => x.Id)
                    .FirstOrDefault();
                if (org != null)
                    return org.Id;

                org = MultiBotDb.Orgs
                    .Where(x => x.OrgName == guild.Name && (x.DiscordId == null || x.DiscordId == ""))
                    .OrderBy(x => x.Id)
                    .FirstOrDefault();
                if (org != null)
                {
                    org.DiscordId = discordId;
                    MultiBotDb.SaveChanges();
                    return org.Id;
                }

                org = new Orgs { OrgName = guild.Name, DiscordId = discordId };
                MultiBotDb.Orgs.Add(org);
                MultiBotDb.SaveChanges();
                return org.Id;
            }
            catch (Exception e)
            {
                Console.WriteLine($"[ORG] Lookup failed for guild {guild.Id}: {e}");
                throw;
            }
        }

        private int GetHighestOrgId()
        {
            return MultiBotDb.Orgs.ToList().OrderBy(x => x.Id).First().Id;
        }
    }
}
