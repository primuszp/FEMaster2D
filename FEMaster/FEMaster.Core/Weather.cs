using System;
using System.Collections.Generic;
using System.Linq;

namespace FEMaster.Core
{
    /// <summary>The weather at one hour: temperature of the air in degrees Celsius and sunshine on the surface in W/m2.</summary>
    public readonly record struct WeatherHour(double Hour, double Air, double Sun);

    /// <summary>Turns air, sun, sky and wind into one temperature beside the surface, for <see cref="ConditionKind.HeatExchange"/>.</summary>
    public static class Weather
    {
        private const double Day = 24, Second = 3600, WarmestHour = 15;
        private const double StefanBoltzmann = 5.67e-8, Emissivity = 0.93, Zero = 273.15;

        /// <summary>A cloudless day: the air is coldest at sunrise and warmest at 15 h, the sun highest halfway between sunrise and sunset.</summary>
        public static WeatherHour[] ClearDay(double coldest, double warmest, double sunrise, double sunset, double highestSun)
        {
            if (!(sunrise >= 0 && sunrise < WarmestHour && sunset > WarmestHour && sunset <= Day)) throw new InvalidOperationException("The sun rises before 15 h, and sets after that and before 24 h.");
            if (!(highestSun >= 0) || !(warmest >= coldest) || !double.IsFinite(coldest + warmest + highestSun)) throw new InvalidOperationException("The warmest air must be above the coldest, and the sun cannot be negative.");
            return Enumerable.Range(0, (int)Day).Select(h =>
            {
                double since = (h - sunrise + Day) % Day, rise = WarmestHour - sunrise;
                double share = since < rise ? (1 - Math.Cos(Math.PI * since / rise)) / 2 : (1 + Math.Cos(Math.PI * (since - rise) / (Day - rise))) / 2;
                double sun = h > sunrise && h < sunset ? highestSun * Math.Sin(Math.PI * (h - sunrise) / (sunset - sunrise)) : 0;
                return new WeatherHour(h, Math.Round(coldest + share * (warmest - coldest), 1), Math.Round(sun));
            }).ToArray();
        }

        /// <summary>
        /// The temperature of air that would heat the surface as much as air, sun and sky together, over the seconds of the days,
        /// and the heat it exchanges in W/m2 and degree. What the surface radiates is taken as linear around its mean temperature.
        /// </summary>
        /// <param name="absorbed">Share of the sunshine that the surface takes up.</param>
        /// <param name="wind">In m/s.</param>
        /// <param name="colderSky">How much colder than the air the sky is.</param>
        public static (TimeCurve Surroundings, double Exchange) OnSurface(IReadOnlyList<WeatherHour> hours, double absorbed, double wind, double colderSky)
        {
            if (hours.Count < 2 || !hours.All(h => h.Hour >= 0 && h.Sun >= 0 && h.Air > -Zero && double.IsFinite(h.Hour + h.Air + h.Sun)) || hours.Zip(hours.Skip(1)).Any(p => p.Second.Hour <= p.First.Hour))
                throw new InvalidOperationException("The weather needs at least two hours, one after the other from 0 on, with sunshine of 0 or more.");
            if (!(absorbed >= 0 && absorbed <= 1) || !(wind >= 0) || !(colderSky >= 0) || !double.IsFinite(wind + colderSky))
                throw new InvalidOperationException("The absorbed share is between 0 and 1; wind and the difference to the sky cannot be negative.");

            // the last hour runs on into the first one of the next round
            double round = Math.Max(Math.Ceiling(hours[^1].Hour / Day), 1) * Day;
            var (first, last) = (hours[0], hours[^1]);
            var all = hours.ToList();
            if (first.Hour > 0)
            {
                double gap = first.Hour + round - last.Hour, share = (round - last.Hour) / gap;
                all.Insert(0, new WeatherHour(0, last.Air + share * (first.Air - last.Air), last.Sun + share * (first.Sun - last.Sun)));
            }
            if (last.Hour < round) all.Add(all[0] with { Hour = round });
            double Mean(Func<WeatherHour, double> of) => all.Zip(all.Skip(1)).Sum(p => (of(p.First) + of(p.Second)) / 2 * (p.Second.Hour - p.First.Hour)) / round;

            double air = Mean(h => h.Air), sun = Mean(h => h.Sun), byWind = 5.7 + 3.8 * wind; // McAdams, for wind up to 5 m/s
            double byRadiation = 0, surface = air;
            for (int i = 0; i < 20; i++) // the mean temperature of the surface decides how much it radiates
            {
                double warm = surface + Zero, cold = Math.Max(air - colderSky + Zero, 0);
                byRadiation = Emissivity * StefanBoltzmann * (warm * warm + cold * cold) * (warm + cold);
                surface = air + (absorbed * sun - byRadiation * colderSky) / (byWind + byRadiation);
            }
            double exchange = byWind + byRadiation;
            var curve = new TimeCurve("Weather", round * Second, all.Select(h =>
                (h.Hour * Second, Math.Round(h.Air + (absorbed * h.Sun - byRadiation * colderSky) / exchange, 2))).ToArray());
            curve.Validate();
            return (curve, exchange);
        }
    }
}
