#nullable enable
using System.Linq;

namespace FreshRoot;

// CN100 chn_aeterna.twn, chn_ilrustrea_{2..54}.wdm and
// enterablespecialchannel.etc, [ilrustrea] 8751.
// Only the shared prerequisites. A gate is not a spawned encounter
// and must not itself debit an expedition pass or ordinary dungeon fees.
internal static class AeternaStory
{
    internal const uint Town = 47;
    internal const uint Unlock = 8751;
    internal const uint Descent = 8775;
    internal const int EquipmentBox = 490019967;
    internal const string EquipmentBoxName = "内陆调查者装备礼盒";
    internal static bool Episode(uint quest) => quest is >=8749 and <=8776;

    internal static bool Open(CharRow? row,uint area) =>
        area <= 54 && row is { Level: >= 100 } &&
        QuestCatalog.EffectiveCompleted(row).Contains(Unlock);

    // 400001172, 400001176, 400001177: Harbor_Town00 [NPC].
    internal static bool HarborTalk(uint quest) => quest is 8752 or 8753 or 8765 or 8766 or 8776;

    internal static bool AtHarbor(GameSession s) =>
        s.Phase=="Town" && s.Town==Town && s.Area==1 && Open(s.Selected,s.Area);

    // 400000067 uses MAP -1. The original client reports the accepted
    // quest after playback. Merely moving to the harbor is not a report.
    internal static bool DescentReported(GameSession s,byte[] body) =>
        body.Length==6 && body[4]==0 && body[5]==0 &&
        s.Phase=="Town" && s.Town==Town && Open(s.Selected,s.Area) &&
        QuestCatalog.RequirementsMet(s.Selected!,Descent);

    // Fixed difficulty, minimum fatigue, and the start debit in the DGN
    // differ. Only use minimum fatigue here, ahead of a dedicated entry.
    internal static StoryEntry.Door? Linked(uint dungeon) => dungeon switch
    {
        400001003 => new(265,100,4,1,31,4,[],[Unlock],0,15),
        400001004 => new(273,100,4,1,31,4,[],[Unlock],0,15),
        400001005 => new(280,100,4,1,31,4,[],[Unlock],0,15),
        400001006 => new(286,100,4,1,31,4,[],[Unlock],0,15),
        400001007 => new(298,100,4,1,31,4,[],[Unlock],0,15),
        400001008 => new(302,100,4,1,31,4,[],[Unlock],0,15),
        400001009 => new(313,100,4,1,31,4,[],[Unlock],0,15),
        400001010 => new(265,100,4,1,31,4,[],[Unlock],0,30),
        400001011 => new(273,100,4,1,31,4,[],[Unlock],0,30),
        400001012 => new(280,100,4,1,31,4,[],[Unlock],0,30),
        400001013 => new(286,100,4,1,31,4,[],[Unlock],0,30),
        400001014 => new(298,100,4,1,31,4,[],[Unlock],0,30),
        400001015 => new(302,100,4,1,31,4,[],[Unlock],0,30),
        400001016 => new(313,100,4,1,31,4,[],[Unlock],0,30),
        400001053 => new(262,100,4,1,31,1,[],[Unlock],0,4),
        400001058 => new(263,100,4,1,31,1,[],[Unlock],0,4),
        400001063 => new(264,100,4,1,31,1,[],[Unlock],0,4),
        400001073 => new(266,100,4,1,31,1,[],[Unlock],0,4),
        400001078 => new(267,100,4,1,31,1,[],[Unlock],0,4),
        400001083 => new(268,100,4,1,31,1,[],[Unlock],0,4),
        400001088 => new(269,100,4,1,31,1,[],[Unlock],0,4),
        400001093 => new(270,100,4,1,31,1,[],[Unlock],0,4),
        400001098 => new(271,100,4,1,31,1,[],[Unlock],0,4),
        400001103 => new(272,100,4,1,31,1,[],[Unlock],0,4),
        400001113 => new(274,100,4,1,31,1,[],[Unlock],0,4),
        400001118 => new(275,100,4,1,31,1,[],[Unlock],0,4),
        400001123 => new(276,100,4,1,31,1,[],[Unlock],0,4),
        400001128 => new(277,100,4,1,31,1,[],[Unlock],0,4),
        400001133 => new(278,100,4,1,31,1,[],[Unlock],0,4),
        400001138 => new(279,100,4,1,31,1,[],[Unlock],0,4),
        400001148 => new(281,100,4,1,31,1,[],[Unlock],0,4),
        400001153 => new(282,100,4,1,31,1,[],[Unlock],0,4),
        400001158 => new(283,100,4,1,31,1,[],[Unlock],0,4),
        400001163 => new(284,100,4,1,31,1,[],[Unlock],0,4),
        400001168 => new(285,100,4,1,31,1,[],[Unlock],0,4),
        400001178 => new(287,100,4,1,31,1,[],[Unlock],0,4),
        400001183 => new(288,100,4,1,31,1,[],[Unlock],0,4),
        400001188 => new(289,100,4,1,31,1,[],[Unlock],0,4),
        400001193 => new(290,100,4,1,31,1,[],[Unlock],0,4),
        400001198 => new(291,100,4,1,31,1,[],[Unlock],0,4),
        400001203 => new(292,100,4,1,31,1,[],[Unlock],0,4),
        400001208 => new(293,100,4,1,31,1,[],[Unlock],0,4),
        400001213 => new(294,100,4,1,31,1,[],[Unlock],0,4),
        400001218 => new(295,100,4,1,31,1,[],[Unlock],0,4),
        400001223 => new(296,100,4,1,31,1,[],[Unlock],0,4),
        400001228 => new(297,100,4,1,31,1,[],[Unlock],0,4),
        400001238 => new(299,100,4,1,31,1,[],[Unlock],0,4),
        400001243 => new(300,100,4,1,31,1,[],[Unlock],0,4),
        400001248 => new(301,100,4,1,31,1,[],[Unlock],0,4),
        400001258 => new(303,100,4,1,31,1,[],[Unlock],0,4),
        400001263 => new(304,100,4,1,31,1,[],[Unlock],0,4),
        400001268 => new(305,100,4,1,31,1,[],[Unlock],0,4),
        400001273 => new(306,100,4,1,31,1,[],[Unlock],0,4),
        400001278 => new(307,100,4,1,31,1,[],[Unlock],0,4),
        400001283 => new(308,100,4,1,31,1,[],[Unlock],0,4),
        400001288 => new(309,100,4,1,31,1,[],[Unlock],0,4),
        400001293 => new(310,100,4,1,31,1,[],[Unlock],0,4),
        400001298 => new(311,100,4,1,31,1,[],[Unlock],0,4),
        400001302 => new(314,100,4,1,31,1,[],[Unlock],0,4),
        400001303 => new(312,100,4,1,31,1,[],[Unlock],0,4),
        _ => null
    };
}
