using System.Text.Json;
using SomeIP.Core;

public class CodecTests
{
    static JsonElement Obj(string json) => JsonSerializer.Deserialize<JsonElement>(json);

    [Fact]
    public void LayoutAndExactScaling()
    {
        Field[] f = [new("t","Int16","LE",0.1m,-40),new("n","UInt32"),new("b","Bool"),
            new("s","Utf8",Length:5),new("id","Bytes",Length:2)];
        var encoded = PayloadCodec.Encode(f, Obj("""{"id":"aa55","s":"車","b":true,"t":-40.2,"n":305419896}"""));
        Assert.Equal("FEFF1234567801E8BB8A0000AA55", Convert.ToHexString(encoded));
        var decoded = PayloadCodec.Decode(f, encoded);
        Assert.Null(decoded.Error);
        Assert.Equal(-40.2m, decoded.Values!["t"]);
        Assert.Equal("車", decoded.Values["s"]);
        Assert.Equal(true, decoded.Values["b"]);
        Assert.Equal("AA55", decoded.Values["id"]);
    }

    [Theory]
    [InlineData("Int8", "-128", "80")]
    [InlineData("UInt8", "255", "FF")]
    [InlineData("Int16", "-32768", "8000")]
    [InlineData("UInt16", "65535", "FFFF")]
    [InlineData("Int32", "-2147483648", "80000000")]
    [InlineData("UInt32", "4294967295", "FFFFFFFF")]
    [InlineData("Int64", "-9223372036854775808", "8000000000000000")]
    [InlineData("UInt64", "18446744073709551615", "FFFFFFFFFFFFFFFF")]
    [InlineData("Float32", "1.5", "3FC00000")]
    [InlineData("Float64", "-2.5", "C004000000000000")]
    public void NumericRoundTrip(string type, string number, string hex)
    {
        Field[] fields = [new("x", type)];
        var bytes = PayloadCodec.Encode(fields, Obj("{\"x\":" + number + "}"));
        Assert.Equal(hex, Convert.ToHexString(bytes));
        Assert.Equal(bytes, PayloadCodec.Encode(fields, JsonSerializer.SerializeToElement(PayloadCodec.Decode(fields, bytes).Values)));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"x":256}""")]
    [InlineData("""{"x":-1}""")]
    [InlineData("""{"x":1.1}""")]
    [InlineData("""{"x":null}""")]
    [InlineData("""{"x":"42"}""")]
    [InlineData("""{"x":1,"z":2}""")]
    [InlineData("""{"x":1,"x":2}""")]
    public void RejectInvalid(string json) =>
        Assert.Throws<FormatException>(() => PayloadCodec.Encode([new("x", "UInt8")], Obj(json)));

    [Fact]
    public void DecodeFailureDoesNotInventValues()
    {
        Assert.Equal("length_mismatch", PayloadCodec.Decode([new("x", "Int16")], [1]).Error);
        Assert.NotNull(PayloadCodec.Decode([new("x", "Float32")], [0x7f, 0x80, 0, 0]).Error);
        Assert.NotNull(PayloadCodec.Decode([new("x", "Bool")], [2]).Error);
        Assert.NotNull(PayloadCodec.Decode([new("x", "Utf8", Length: 1)], [255]).Error);
        Assert.Throws<FormatException>(() => PayloadCodec.Validate([new("x", "Int16", Scale: 0)]));
        Assert.Throws<FormatException>(() => PayloadCodec.Validate([new("x", "Int16"), new("x", "Bool")]));
    }
}
