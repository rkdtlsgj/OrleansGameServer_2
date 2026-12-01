using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace OrleansGameServer.Common.Protocol;

public static class PacketReader
{
    /// <summary>수신 버퍼가 유효할 때 JSON을 독립 객체로 변환하고 뒤에 다른 JSON 값이 있으면 거부한다.</summary>
    public static T Deserialize<T>(PacketView packet, JsonTypeInfo<T> jsonTypeInfo)
    {
        if (jsonTypeInfo is null) 
            throw new ArgumentNullException(nameof(jsonTypeInfo));

        try
        {
            var reader = new Utf8JsonReader(packet.Payload, isFinalBlock: true, state: default);

            T? value = JsonSerializer.Deserialize(ref reader, jsonTypeInfo);

            //값이 없거나 잘못된 경우
            if (value is null || reader.Read())
            {
                throw new JsonException("json의 값이 잘못되었다");
            }

            return value;
        }
        catch (JsonException error)
        {
            throw new ProtocolException("잘못된 json", error);
        }
    }
}

