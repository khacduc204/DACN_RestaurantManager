using KD_Restaurant.Models;
using Microsoft.EntityFrameworkCore;

namespace KD_Restaurant.Services;

public readonly record struct MenuRating(int Ones, int Twos, int Threes, int Fours, int Fives)
{
    public int Count => Ones + Twos + Threes + Fours + Fives;
    public double Score => Count == 0 ? 5d :
        Math.Round((Ones + 2d * Twos + 3d * Threes + 4d * Fours + 5d * Fives) / Count, 1, MidpointRounding.AwayFromZero);
    public string Display => Score.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
    public int Votes(int stars) => stars switch { 1 => Ones, 2 => Twos, 3 => Threes, 4 => Fours, 5 => Fives, _ => 0 };
}

public static class MenuRatingService
{
    public static IQueryable<tblMenuReview> PublicReviews(KDContext db) =>
        db.tblMenuReview.AsNoTracking().Where(r => r.IsActive == true && r.Rating >= 1 && r.Rating <= 5);

    // Each SQL group returns only five counters, shared by the score, count and histogram.
    private static IQueryable<Bucket> Groups(KDContext db, int[] ids) =>
        PublicReviews(db).Where(r => ids.Contains(r.IdMenuItem)).GroupBy(r => r.IdMenuItem)
            .Select(g => new Bucket(g.Key, new MenuRating(
                g.Count(r => r.Rating == 1), g.Count(r => r.Rating == 2), g.Count(r => r.Rating == 3),
                g.Count(r => r.Rating == 4), g.Count(r => r.Rating == 5))));

    private sealed record Bucket(int Id, MenuRating Summary);

    public static async Task<Dictionary<int,MenuRating>> LoadAsync(KDContext db, IEnumerable<int> dishIds)
    {
        var ids = dishIds.Where(id => id > 0).Distinct().ToArray();
        if (ids.Length == 0) return [];
        return await Groups(db, ids).ToDictionaryAsync(x => x.Id, x => x.Summary);
    }

    public static Dictionary<int,MenuRating> Load(KDContext db, int[] ids) =>
        ids.Length == 0 ? [] : Groups(db, ids).ToDictionary(x => x.Id, x => x.Summary);
}
