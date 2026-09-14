using System;
using System.Collections.Generic;
using System.Text;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CharacterDevelopment;
using TaleWorlds.Core;

namespace MeritMod.Core
{
    /// <summary>
    /// 侍从背景生成器（方案 B）
    /// 家庭段按文化抽 1 条（文化不可用则走通用保底池），童年/少年/青年/成年各随机抽 1 条；
    /// 五条句子的倾向等权累加，**逐条写进原生五个人格特质**（得分 ≥1 正向、≤-1 反向、0 保持 0），
    /// 性格句按强度降序取最多 MaxPersonalitySentences 句连成一行。
    /// </summary>
    public static class SquireBackgroundGenerator
    {
        private static readonly Random _rng = new Random();

        /// <summary>文末性格句最多出几句</summary>
        public const int MaxPersonalitySentences = 3;

        /// <summary>文末性格句的强度门槛：只有 |得分| 达到此值才算「突出性格」</summary>
        public const int PersonalityThreshold = 2;

        /// <summary>一次生成的完整结果</summary>
        public sealed class BackgroundResult
        {
            public string CultureId;
            /// <summary>家庭段是否走了通用保底池</summary>
            public bool CultureFallback;

            public SquireBgOption Family;
            public SquireBgOption Child;
            public SquireBgOption Teen;
            public SquireBgOption Youth;
            public SquireBgOption Adult;

            /// <summary>五个特质的累加得分，下标即 BgTrait</summary>
            public int[] Scores = new int[5];
            /// <summary>实际写进原生特质的等级（clamp 到 -2..2，含 0）</summary>
            public int[] TraitLevels = new int[5];

            /// <summary>最强倾向（仅用于日志与排查，人格不再只写这一条）</summary>
            public BgTrait DominantTrait;
            public int DominantScore;

            public string PersonalityText;
        }

        // ---------- 生成 ----------

        /// <summary>生成背景；任何异常都返回 null，由调用方降级为「只写军事记录」</summary>
        public static BackgroundResult Generate(string cultureId)
        {
            try
            {
                BackgroundResult r = new BackgroundResult();
                r.CultureId = cultureId;

                bool isFallback;
                List<SquireBgOption> familyPool = SquireBackgroundData.ResolveFamily(cultureId, out isFallback);
                r.CultureFallback = isFallback;
                if (isFallback)
                {
                    MeritDebug.Log("侍从背景", string.Format("文化不可用(\"{0}\")，家庭段走通用保底池",
                        string.IsNullOrEmpty(cultureId) ? "空" : cultureId));
                }

                r.Family = PickOne(familyPool);
                r.Child = PickOne(SquireBackgroundData.Childhood);
                r.Teen = PickOne(SquireBackgroundData.Adolescence);
                r.Youth = PickOne(SquireBackgroundData.Youth);
                r.Adult = PickOne(SquireBackgroundData.Adulthood);

                Accumulate(r.Scores, r.Family);
                Accumulate(r.Scores, r.Child);
                Accumulate(r.Scores, r.Teen);
                Accumulate(r.Scores, r.Youth);
                Accumulate(r.Scores, r.Adult);

                // 逐条得出写入等级（含 0）：侍从人格完全由背景故事决定，不残留 HeroCreator 的随机值
                for (int i = 0; i < r.TraitLevels.Length; i++)
                {
                    r.TraitLevels[i] = Clamp(r.Scores[i], -2, 2);
                }

                // 最强倾向：按绝对值取最大者，并列时随机（只用于日志）
                int top = 0;
                for (int i = 1; i < r.Scores.Length; i++)
                {
                    if (Math.Abs(r.Scores[i]) > Math.Abs(r.Scores[top])) top = i;
                }
                List<int> ties = new List<int>();
                for (int i = 0; i < r.Scores.Length; i++)
                {
                    if (Math.Abs(r.Scores[i]) == Math.Abs(r.Scores[top])) ties.Add(i);
                }
                int chosen = ties[_rng.Next(ties.Count)];
                r.DominantTrait = (BgTrait)chosen;
                r.DominantScore = r.Scores[chosen];

                r.PersonalityText = BuildPersonalityLine(r.Scores);

                MeritDebug.Log("侍从背景", string.Format("生成完毕 文化={0}{1} 最强={2}({3}) 写入=[{4}]",
                    string.IsNullOrEmpty(cultureId) ? "空" : cultureId,
                    r.CultureFallback ? "·保底" : "",
                    r.DominantTrait, r.DominantScore,
                    string.Join(",", Array.ConvertAll(r.TraitLevels, v => v.ToString()))));
                return r;
            }
            catch (Exception ex)
            {
                MeritDebug.Log("侍从背景", string.Format("生成异常，本侍从跳过背景段: {0}", ex.Message));
                return null;
            }
        }

        // ---------- 文本装配 ----------

        /// <summary>拼成一段百科背景（每句一行，末尾带换行）；失败时返回空串</summary>
        public static string BuildBackgroundParagraph(BackgroundResult r)
        {
            if (r == null) return string.Empty;
            StringBuilder sb = new StringBuilder();
            AppendLine(sb, r.Family);
            AppendLine(sb, r.Child);
            AppendLine(sb, r.Teen);
            AppendLine(sb, r.Youth);
            AppendLine(sb, r.Adult);
            if (!string.IsNullOrEmpty(r.PersonalityText))
            {
                sb.Append(r.PersonalityText).Append('\n');
            }
            return sb.ToString();
        }

        /// <summary>
        /// 按强度降序生成性格句：得分非 0 的特质各出一句，最多 MaxPersonalitySentences 句，
        /// 用「；」连成一行；全部为 0 时用中性句。
        /// </summary>
        public static string BuildPersonalityLine(int[] scores)
        {
            if (scores == null) return SquireBackgroundData.PersonalityNeutral;

            List<int> order = new List<int>();
            for (int i = 0; i < scores.Length; i++) order.Add(i);
            order.Sort((a, b) =>
            {
                int diff = Math.Abs(scores[b]) - Math.Abs(scores[a]);
                if (diff != 0) return diff;
                return a - b;   // 同强度按固定枚举序，保证同一份分数每次拼出的句子一致
            });

            StringBuilder sb = new StringBuilder();
            int used = 0;

            // 主门槛：只列真正突出的性格（|得分| ≥ PersonalityThreshold）
            for (int k = 0; k < order.Count && used < MaxPersonalitySentences; k++)
            {
                int i = order[k];
                if (Math.Abs(scores[i]) < PersonalityThreshold) break;   // 已按强度排序，后面只会更弱
                AppendSentence(sb, (BgTrait)i, scores[i], ref used);
            }

            // 兜底：一个突出特质都没有时，只取最强的那一个（免得文末一律变成「性情平和」）
            if (used == 0 && order.Count > 0)
            {
                int i = order[0];
                if (Math.Abs(scores[i]) >= 1) AppendSentence(sb, (BgTrait)i, scores[i], ref used);
            }

            if (used == 0) return SquireBackgroundData.PersonalityNeutral;
            sb.Append('。');
            return sb.ToString();
        }

        private static void AppendSentence(StringBuilder sb, BgTrait trait, int score, ref int used)
        {
            string sentence = SquireBackgroundData.GetPersonalityText(trait, score > 0);
            if (string.IsNullOrEmpty(sentence)) return;
            if (used > 0) sb.Append('；');
            sb.Append(TrimTailPeriod(sentence));
            used++;
        }

        // ---------- 原生人格 ----------

        /// <summary>
        /// 把五个特质逐条写进原生人格（**含 0**，保证人格与背景一致）。
        /// 刻意不调 ClearTraits()：那会连政治倾向(Egalitarian/Oligarchic/Authoritarian)与 Persona 等隐藏特质一起清掉。
        /// </summary>
        public static void ApplyTraits(Hero hero, BackgroundResult r)
        {
            if (hero == null || r == null || r.TraitLevels == null) return;
            for (int i = 0; i < r.TraitLevels.Length; i++)
            {
                BgTrait trait = (BgTrait)i;
                try
                {
                    hero.SetTraitLevel(ToTraitObject(trait), r.TraitLevels[i]);
                }
                catch (Exception ex)
                {
                    MeritDebug.Log("侍从背景", string.Format("写入特质 {0} 异常: {1}", trait, ex.Message));
                }
            }
        }

        public static TraitObject ToTraitObject(BgTrait trait)
        {
            switch (trait)
            {
                case BgTrait.Mercy: return DefaultTraits.Mercy;
                case BgTrait.Valor: return DefaultTraits.Valor;
                case BgTrait.Honor: return DefaultTraits.Honor;
                case BgTrait.Generosity: return DefaultTraits.Generosity;
                default: return DefaultTraits.Calculating;
            }
        }

        /// <summary>取角色文化 StringId；不可用/读取失败返回空串（交给保底池，绝不假造文化）</summary>
        public static string CultureIdOf(CharacterObject character)
        {
            try
            {
                if (character == null || character.Culture == null) return string.Empty;
                string id = character.Culture.StringId;
                return string.IsNullOrEmpty(id) ? string.Empty : id;
            }
            catch (Exception ex)
            {
                MeritDebug.Log("侍从背景", string.Format("读取文化异常，家庭段走保底: {0}", ex.Message));
                return string.Empty;
            }
        }

        // ---------- 内部工具 ----------

        private static SquireBgOption PickOne(List<SquireBgOption> pool)
        {
            if (pool == null || pool.Count == 0) return null;
            return pool[_rng.Next(pool.Count)];
        }

        private static void Accumulate(int[] score, SquireBgOption option)
        {
            if (option == null) return;
            int i = (int)option.Trait;
            if (i < 0 || i >= score.Length) return;
            score[i] += option.Delta;

            // 双刃：正面经历在抬升主特质的同时，压一个副作用特质（副作用表在数据层，便于调比例）
            if (option.Delta > 0)
            {
                int neg = SquireBackgroundData.GetNegTraitIndex(option.Id);
                if (neg >= 0 && neg < score.Length && neg != i) score[neg] -= 1;
            }
        }

        private static void AppendLine(StringBuilder sb, SquireBgOption option)
        {
            if (option == null || string.IsNullOrEmpty(option.Text)) return;
            sb.Append(option.Text).Append('\n');
        }

        private static string TrimTailPeriod(string text)
        {
            if (!string.IsNullOrEmpty(text) && text.EndsWith("。", StringComparison.Ordinal))
            {
                return text.Substring(0, text.Length - 1);
            }
            return text;
        }

        private static int Clamp(int value, int min, int max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }
    }
}
