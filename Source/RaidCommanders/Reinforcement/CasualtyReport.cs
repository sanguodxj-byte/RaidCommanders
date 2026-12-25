namespace RaidCommanders.Reinforcement
{
    public readonly struct CasualtyReport
    {
        public readonly int Alive;
        public readonly int Downed;
        public readonly int Dead;
        public readonly int Baseline;

        public CasualtyReport(int alive, int downed, int dead, int baseline)
        {
            Alive = alive;
            Downed = downed;
            Dead = dead;
            Baseline = baseline;
        }

        public float CasualtyRatio
        {
            get
            {
                if (Baseline <= 0)
                    return 0f;
                return (float)(Downed + Dead) / Baseline;
            }
        }
    }
}
