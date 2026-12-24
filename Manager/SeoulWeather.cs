using System.IO;
using System.Net.Http;
using FourLeafServer;

namespace FourLeafManager;

/// <summary>서울 날씨 예보를 Open-Meteo 에서 받는다. 보내는 것은 서울 좌표뿐이다.</summary>
internal static class SeoulWeather
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 256 * 1024 };

    /// <summary>지금부터 24시간의 마을 날씨 값(0시~23시). 실패하면 사용자에게 보여 줄 문장을 담은 <see cref="IOException"/>.</summary>
    public static async Task<List<int>> GetAsync(DateTime kst)
    {
        try { return WeatherForecast.Read(await Http.GetStringAsync(WeatherForecast.Url), kst); }
        catch (InvalidDataException ex) { throw new IOException(ex.Message, ex); }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            throw new IOException("서울 날씨를 받지 못했습니다. 인터넷 연결을 확인하세요.", ex);
        }
    }
}
