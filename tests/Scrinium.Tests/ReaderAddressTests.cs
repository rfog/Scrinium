using Scrinium.Core.Config;
using Xunit;

public sealed class ReaderAddressTests
{
    [Theory]
    [InlineData("mi-servidor:8787", "https://mi-servidor:8787/lector")]
    [InlineData("  https://192.168.1.20:8787  ", "https://192.168.1.20:8787/lector")]
    [InlineData("http://localhost:8787/", "http://localhost:8787/lector")]
    [InlineData("https://mi-servidor:8787/lector#leidos", "https://mi-servidor:8787/lector")]
    [InlineData("https://mi-servidor:8787/otra", "https://mi-servidor:8787/otra")]
    public void ATypedServerBecomesTheReader(string typed, string expected) => Assert.Equal(expected, ReaderAddress.Normalize(typed));

    [Theory]
    [InlineData("mi-nas:5543", "https://mi-nas:5543/")]
    [InlineData("https://otro-nas:5443/", "https://otro-nas:5443/")]
    [InlineData("otro-nas:5443/libros", "https://otro-nas:5443/libros")]
    public void AnAppAtTheRootKeepsItsRoot(string typed, string expected) => Assert.Equal(expected, ReaderAddress.Normalize(typed, "/"));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ftp://mi-servidor/lector")]
    [InlineData("file:///C:/lector")]
    [InlineData("javascript:alert(1)")]
    public void WhatIsNotAWebAddressIsRefused(string typed) => Assert.Null(ReaderAddress.Normalize(typed));

    [Theory]
    [InlineData("https://mi-servidor:8787/?ir=lector", true)] // the login page, on the way back
    [InlineData("https://MI-SERVIDOR:8787/api/v1/reader/state", true)]
    [InlineData("about:blank", true)]
    [InlineData("https://mi-servidor:8788/lector", false)]
    [InlineData("http://mi-servidor:8787/lector", false)]
    [InlineData("https://www.gaussianos.com/articulo", false)] // an article's original goes to the browser
    public void OnlyTheServerStaysInTheWindow(string target, bool stays) =>
        Assert.Equal(stays, ReaderAddress.SameServer("https://mi-servidor:8787/lector", new Uri(target)));
}
