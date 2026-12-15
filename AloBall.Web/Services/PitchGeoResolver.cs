using System.Globalization;
using System.Text.RegularExpressions;
using AloBall.Web.Data.Entities;

namespace AloBall.Web.Services;

public class PitchMapMarkerDto
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string City { get; set; } = string.Empty;
    public string District { get; set; } = string.Empty;
    public string FullAddress { get; set; } = string.Empty;
    public string SupportedFormats { get; set; } = string.Empty;
    public string SurfaceType { get; set; } = string.Empty;
    public string? Facilities { get; set; }
    public string? OpeningHours { get; set; }
    public decimal? IndicativePricePerHour { get; set; }
    public string? ImageUrl { get; set; }
    public int TotalPitches { get; set; }
    public double Lat { get; set; }
    public double Lng { get; set; }
    public bool IsExactCoordinate { get; set; }
    public double? DistanceKm { get; set; }
    public bool IsPartner { get; set; } = true;
}

/// <summary>
/// Độ phân giải tọa độ WGS-84 chuẩn khoa học cho các cụm sân bóng (không cần thêm cột DB)
/// và phép tính khoảng cách trắc địa Haversine (R = 6371.0088 km - WGS84 mean earth radius).
/// </summary>
public static class PitchGeoResolver
{
    private const double EarthMeanRadiusKm = 6371.0088;

    private static readonly Regex AtCoordsRegex = new(@"@(-?\d{1,2}\.\d{3,}),(-?\d{1,3}\.\d{3,})", RegexOptions.Compiled);
    private static readonly Regex ParamCoordsRegex = new(@"(?:[?&](?:q|ll|center)=|!3d)(-?\d{1,2}\.\d{3,})(?:,|!4d)(-?\d{1,3}\.\d{3,})", RegexOptions.Compiled);

    // Tọa độ chính xác WGS-84 của các cụm sân đối tác & cụm sân nổi tiếng tại Việt Nam
    private static readonly (string Keyword, double Lat, double Lng)[] KnownVenues =
    {
        ("thành phát", 21.00592, 105.79895),
        ("hoàng minh giám", 21.00592, 105.79895),
        ("thủy lợi", 21.00745, 105.82468),
        ("chùa bộc", 21.00745, 105.82468),
        ("pvv", 21.03142, 105.78962),
        ("vinaconex 39", 21.03142, 105.78962),
        ("trần thái tông", 21.03142, 105.78962),
        ("bách khoa", 21.00388, 105.84775),
        ("đại cồ việt", 21.00388, 105.84775),
        ("mỹ đình", 21.02045, 105.76390),
        ("lê đức thọ", 21.02045, 105.76390),
        ("hoàng cầu", 21.01690, 105.82290),
        ("bộ công an", 20.98540, 105.80580),
        ("nguyễn xiển", 20.98540, 105.80580),
        ("ciputra", 21.07620, 105.79910),
        ("tây hồ", 21.07150, 105.81890),
        ("cổ linh", 21.02780, 105.90120),
        ("long biên", 21.03450, 105.89420),
        ("la khê", 20.97180, 105.76250),
        ("đông anh", 21.14160, 105.84920),
        ("phú mỹ hưng", 10.72895, 106.72195),
        ("thanh đa", 10.81842, 106.73390),
        ("bình quới", 10.81842, 106.73390),
        ("chảo lửa", 10.80215, 106.65980),
        ("phan thúc duyện", 10.80215, 106.65980),
        ("rạch miễu", 10.79595, 106.68870),
        ("làng đại học", 10.87580, 106.80190),
        ("tuyên sơn", 16.03295, 108.22160),
    };

    // Tâm tọa độ quận/huyện/thành phố lớn tại Việt Nam (fallback khi sân mới chưa có @lat,lng trong MapLink)
    private static readonly (string Keyword, double Lat, double Lng)[] DistrictCentroids =
    {
        // Hà Nội
        ("cầu giấy", 21.0306, 105.7905),
        ("đống đa", 21.0152, 105.8266),
        ("hai bà trưng", 21.0058, 105.8568),
        ("ba đình", 21.0338, 105.8142),
        ("hoàn kiếm", 21.0285, 105.8542),
        ("thanh xuân", 20.9949, 105.8065),
        ("nam từ liêm", 21.0185, 105.7582),
        ("bắc từ liêm", 21.0695, 105.7604),
        ("hoàng mai", 20.9742, 105.8545),
        ("hà đông", 20.9715, 105.7788),
        ("long biên", 21.0362, 105.8931),
        ("tây hồ", 21.0685, 105.8235),
        ("gia lâm", 21.0235, 105.9420),
        ("đông anh", 21.1375, 105.8475),
        ("thanh trì", 20.9410, 105.8455),
        ("hoài đức", 21.0245, 105.7025),
        // TP.HCM
        ("quận 7", 10.7340, 106.7218),
        ("bình thạnh", 10.8106, 106.7091),
        ("tân bình", 10.8015, 106.6526),
        ("phú nhuận", 10.7992, 106.6803),
        ("thủ đức", 10.8494, 106.7537),
        ("quận 1", 10.7757, 106.7004),
        ("quận 3", 10.7844, 106.6844),
        ("quận 10", 10.7746, 106.6679),
        ("gò vấp", 10.8387, 106.6653),
        ("quận 2", 10.7873, 106.7498),
        ("bình tân", 10.7652, 106.6038),
        // Đà Nẵng & các tỉnh thành khác
        ("hải châu", 16.0471, 108.2199),
        ("sơn trà", 16.0862, 108.2400),
        ("ngũ hành sơn", 16.0046, 108.2506),
        ("đà nẵng", 16.0544, 108.2022),
        ("hải phòng", 20.8449, 106.6881),
        ("cần thơ", 10.0452, 105.7469),
        ("bình dương", 10.9804, 106.6519),
        ("đồng nai", 10.9447, 106.8243),
        ("huế", 16.4637, 107.5909),
        ("nha trang", 12.2388, 109.1967),
        ("tp.hcm", 10.7769, 106.7009),
        ("hồ chí minh", 10.7769, 106.7009),
        ("hà nội", 21.0278, 105.8342),
    };

    public static (double Lat, double Lng, bool IsExact) ResolveCoordinates(PitchVenue venue)
    {
        // 1. Trích xuất tọa độ chuẩn từ MapLink nếu quản trị viên dán URL có @lat,lng hoặc ?q=lat,lng
        if (!string.IsNullOrWhiteSpace(venue.MapLink))
        {
            if (TryExtractCoordsFromUrl(venue.MapLink, out double lat, out double lng))
                return (lat, lng, true);
        }

        // 2. Tra cứu danh mục cụm sân tọa độ chuẩn WGS-84
        var searchable = $"{venue.Name} {venue.FullAddress}".ToLowerInvariant();
        foreach (var item in KnownVenues)
        {
            if (searchable.Contains(item.Keyword))
                return (item.Lat, item.Lng, true);
        }

        // 3. Fallback theo tâm quận/huyện/thành phố + độ lệch tất định nhỏ để không chồng điểm
        var areaText = $"{venue.District} {venue.City} {venue.FullAddress}".ToLowerInvariant();
        foreach (var c in DistrictCentroids)
        {
            if (areaText.Contains(c.Keyword))
            {
                var (dLat, dLng) = DeterministicJitter(venue.Id);
                return (Math.Round(c.Lat + dLat, 5), Math.Round(c.Lng + dLng, 5), false);
            }
        }

        // Default fallback: Trung tâm Hà Nội
        var (defLat, defLng) = DeterministicJitter(venue.Id);
        return (Math.Round(21.0278 + defLat, 5), Math.Round(105.8342 + defLng, 5), false);
    }

    public static bool TryExtractCoordsFromUrl(string url, out double lat, out double lng)
    {
        lat = 0;
        lng = 0;
        if (string.IsNullOrWhiteSpace(url)) return false;

        var m = AtCoordsRegex.Match(url);
        if (!m.Success) m = ParamCoordsRegex.Match(url);
        if (!m.Success) return false;

        if (double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedLat) &&
            double.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedLng) &&
            parsedLat is >= -90 and <= 90 &&
            parsedLng is >= -180 and <= 180)
        {
            lat = parsedLat;
            lng = parsedLng;
            return true;
        }
        return false;
    }

    /// <summary>
    /// Công thức Haversine tính khoảng cách trắc địa (km) trên mặt cầu WGS-84.
    /// </summary>
    public static double ComputeHaversineKm(double lat1, double lng1, double lat2, double lng2)
    {
        double dLat = DegreesToRadians(lat2 - lat1);
        double dLng = DegreesToRadians(lng2 - lng1);
        double rLat1 = DegreesToRadians(lat1);
        double rLat2 = DegreesToRadians(lat2);

        double sinHalfLat = Math.Sin(dLat / 2.0);
        double sinHalfLng = Math.Sin(dLng / 2.0);
        double a = sinHalfLat * sinHalfLat + Math.Cos(rLat1) * Math.Cos(rLat2) * sinHalfLng * sinHalfLng;
        double c = 2.0 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(Math.Max(0.0, 1.0 - a)));
        return Math.Round(EarthMeanRadiusKm * c, 2);
    }

    public static PitchMapMarkerDto ToMapMarker(PitchVenue venue, double? userLat = null, double? userLng = null)
    {
        var (lat, lng, isExact) = ResolveCoordinates(venue);
        double? dist = (userLat.HasValue && userLng.HasValue)
            ? ComputeHaversineKm(userLat.Value, userLng.Value, lat, lng)
            : null;

        return new PitchMapMarkerDto
        {
            Id = venue.Id,
            Name = venue.Name,
            City = venue.City,
            District = venue.District,
            FullAddress = venue.FullAddress,
            SupportedFormats = venue.SupportedFormats,
            SurfaceType = venue.SurfaceType,
            Facilities = venue.Facilities,
            OpeningHours = venue.OpeningHours,
            IndicativePricePerHour = venue.IndicativePricePerHour,
            ImageUrl = venue.ImageUrl,
            TotalPitches = venue.TotalPitches,
            Lat = lat,
            Lng = lng,
            IsExactCoordinate = isExact,
            DistanceKm = dist,
            IsPartner = true
        };
    }

    private static double DegreesToRadians(double deg) => deg * (Math.PI / 180.0);

    private static (double dLat, double dLng) DeterministicJitter(Guid id)
    {
        var bytes = id.ToByteArray();
        double normA = (bytes[0] / 255.0) - 0.5; // -0.5 .. +0.5
        double normB = (bytes[1] / 255.0) - 0.5;
        return (normA * 0.008, normB * 0.008);
    }
}
