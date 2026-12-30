namespace FlowERP;

using System;

public static class Rounding
{

    public static decimal R2(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);
}
