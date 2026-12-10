#nullable disable

using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Text;
using System.Xml;
using Xunit;

namespace Jellyfin.Plugin.SSO_Auth.Tests.Auth;

/// <summary>
/// A signed SAML response is only trusted when it was issued to this service provider and is
/// still within its validity window: identity providers often sign every client in a realm with
/// one key, so a signature alone does not say which service provider the response was meant for.
/// </summary>
public class SamlResponseValidationTests
{
    private const string OurAudience = "jellyfin-saml";
    private const string OtherAudience = "some-other-app";
    private const string IdpIssuer = "https://idp.example.invalid/realms/test";

    private static readonly RSA IdpKey = RSA.Create(2048);
    private static readonly string IdpCertificate = CreateCertificate(IdpKey);

    private enum SignedPart
    {
        Response,
        Assertion
    }

    [Fact]
    public void Accepts_SignedResponseForOurAudience()
    {
        var now = DateTimeOffset.UtcNow;
        var response = Load(BuildSignedResponse(
            audiences: new[] { OurAudience },
            conditionsNotBefore: now.AddMinutes(-1),
            conditionsNotOnOrAfter: now.AddMinutes(5),
            subjectNotOnOrAfter: now.AddMinutes(5)));

        Assert.True(response.IsValid(OurAudience));
    }

    [Fact]
    public void Accepts_SignedAssertionForOurAudience()
    {
        var now = DateTimeOffset.UtcNow;
        var response = Load(BuildSignedResponse(
            audiences: new[] { OurAudience },
            conditionsNotBefore: now.AddMinutes(-1),
            conditionsNotOnOrAfter: now.AddMinutes(5),
            subjectNotOnOrAfter: now.AddMinutes(5),
            signedPart: SignedPart.Assertion));

        Assert.True(response.IsValid(OurAudience));
    }

    [Fact]
    public void Accepts_ResponseWithoutAudienceRestrictionThatExpires()
    {
        var now = DateTimeOffset.UtcNow;
        var response = Load(BuildSignedResponse(
            audiences: null,
            conditionsNotBefore: null,
            conditionsNotOnOrAfter: null,
            subjectNotOnOrAfter: now.AddMinutes(5)));

        Assert.True(response.IsValid(OurAudience));
    }

    [Fact]
    public void Accepts_AudienceListThatIncludesOurs()
    {
        var now = DateTimeOffset.UtcNow;
        var response = Load(BuildSignedResponse(
            audiences: new[] { OtherAudience, OurAudience },
            conditionsNotBefore: null,
            conditionsNotOnOrAfter: now.AddMinutes(5),
            subjectNotOnOrAfter: null));

        Assert.True(response.IsValid(OurAudience));
    }

    [Fact]
    public void Accepts_NotBeforeWithinClockSkew()
    {
        var now = DateTimeOffset.UtcNow;
        var response = Load(BuildSignedResponse(
            audiences: new[] { OurAudience },
            conditionsNotBefore: now.AddMinutes(1),
            conditionsNotOnOrAfter: now.AddMinutes(5),
            subjectNotOnOrAfter: now.AddMinutes(5)));

        Assert.True(response.IsValid(OurAudience));
    }

    [Fact]
    public void Rejects_SignedResponseIssuedToAnotherServiceProvider()
    {
        var now = DateTimeOffset.UtcNow;
        var response = Load(BuildSignedResponse(
            audiences: new[] { OtherAudience },
            conditionsNotBefore: now.AddMinutes(-1),
            conditionsNotOnOrAfter: now.AddMinutes(5),
            subjectNotOnOrAfter: now.AddMinutes(5)));

        Assert.False(response.IsValid(OurAudience));
    }

    [Fact]
    public void Rejects_WhenAnyAudienceRestrictionExcludesUs()
    {
        var now = DateTimeOffset.UtcNow;
        var response = Load(BuildSignedResponse(
            audiences: new[] { OurAudience },
            conditionsNotBefore: null,
            conditionsNotOnOrAfter: now.AddMinutes(5),
            subjectNotOnOrAfter: null,
            extraAudienceRestriction: OtherAudience));

        Assert.False(response.IsValid(OurAudience));
    }

    [Fact]
    public void Rejects_ResponseWithoutAnyExpiry()
    {
        var response = Load(BuildSignedResponse(
            audiences: new[] { OurAudience },
            conditionsNotBefore: null,
            conditionsNotOnOrAfter: null,
            subjectNotOnOrAfter: null));

        Assert.False(response.IsValid(OurAudience));
    }

    [Fact]
    public void Rejects_ExpiredConditions()
    {
        var now = DateTimeOffset.UtcNow;
        var response = Load(BuildSignedResponse(
            audiences: new[] { OurAudience },
            conditionsNotBefore: now.AddMinutes(-30),
            conditionsNotOnOrAfter: now.AddMinutes(-10),
            subjectNotOnOrAfter: null));

        Assert.False(response.IsValid(OurAudience));
    }

    [Fact]
    public void Rejects_ExpiredSubjectConfirmation()
    {
        var now = DateTimeOffset.UtcNow;
        var response = Load(BuildSignedResponse(
            audiences: new[] { OurAudience },
            conditionsNotBefore: null,
            conditionsNotOnOrAfter: now.AddMinutes(5),
            subjectNotOnOrAfter: now.AddMinutes(-10)));

        Assert.False(response.IsValid(OurAudience));
    }

    [Fact]
    public void Rejects_NotBeforeInTheFuture()
    {
        var now = DateTimeOffset.UtcNow;
        var response = Load(BuildSignedResponse(
            audiences: new[] { OurAudience },
            conditionsNotBefore: now.AddMinutes(10),
            conditionsNotOnOrAfter: now.AddMinutes(20),
            subjectNotOnOrAfter: now.AddMinutes(20)));

        Assert.False(response.IsValid(OurAudience));
    }

    [Fact]
    public void Rejects_TamperedResponse()
    {
        var now = DateTimeOffset.UtcNow;
        var xml = BuildSignedResponse(
            audiences: new[] { OurAudience },
            conditionsNotBefore: null,
            conditionsNotOnOrAfter: now.AddMinutes(5),
            subjectNotOnOrAfter: now.AddMinutes(5));

        var response = Load(xml.Replace(">alice<", ">mallory<", StringComparison.Ordinal));

        Assert.False(response.IsValid(OurAudience));
    }

    [Fact]
    public void Rejects_ResponseSignedByAnotherKey()
    {
        var now = DateTimeOffset.UtcNow;
        using var otherKey = RSA.Create(2048);
        var xml = BuildSignedResponse(
            audiences: new[] { OurAudience },
            conditionsNotBefore: null,
            conditionsNotOnOrAfter: now.AddMinutes(5),
            subjectNotOnOrAfter: now.AddMinutes(5),
            signingKey: otherKey);

        Assert.False(Load(xml).IsValid(OurAudience));
    }

    private static Response Load(string xml)
    {
        return new Response(IdpCertificate, Convert.ToBase64String(Encoding.UTF8.GetBytes(xml)));
    }

    private static string CreateCertificate(RSA key)
    {
        var request = new CertificateRequest("CN=test-idp", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return Convert.ToBase64String(certificate.Export(X509ContentType.Cert));
    }

    private static string Format(DateTimeOffset value)
    {
        return value.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss'Z'", CultureInfo.InvariantCulture);
    }

    private static string BuildSignedResponse(
        string[] audiences,
        DateTimeOffset? conditionsNotBefore,
        DateTimeOffset? conditionsNotOnOrAfter,
        DateTimeOffset? subjectNotOnOrAfter,
        SignedPart signedPart = SignedPart.Response,
        string extraAudienceRestriction = null,
        RSA signingKey = null)
    {
        var issueInstant = Format(DateTimeOffset.UtcNow);
        var subjectExpiry = subjectNotOnOrAfter is null ? string.Empty : $" NotOnOrAfter=\"{Format(subjectNotOnOrAfter.Value)}\"";
        var notBefore = conditionsNotBefore is null ? string.Empty : $" NotBefore=\"{Format(conditionsNotBefore.Value)}\"";
        var notOnOrAfter = conditionsNotOnOrAfter is null ? string.Empty : $" NotOnOrAfter=\"{Format(conditionsNotOnOrAfter.Value)}\"";

        var restrictions = new StringBuilder();
        if (audiences is not null)
        {
            restrictions.Append("<saml:AudienceRestriction>");
            foreach (var audience in audiences)
            {
                restrictions.Append("<saml:Audience>").Append(audience).Append("</saml:Audience>");
            }

            restrictions.Append("</saml:AudienceRestriction>");
        }

        if (extraAudienceRestriction is not null)
        {
            restrictions.Append("<saml:AudienceRestriction><saml:Audience>")
                .Append(extraAudienceRestriction)
                .Append("</saml:Audience></saml:AudienceRestriction>");
        }

        var xml =
            "<samlp:Response xmlns:samlp=\"urn:oasis:names:tc:SAML:2.0:protocol\" xmlns:saml=\"urn:oasis:names:tc:SAML:2.0:assertion\""
            + $" ID=\"_response\" Version=\"2.0\" IssueInstant=\"{issueInstant}\">"
            + $"<saml:Issuer>{IdpIssuer}</saml:Issuer>"
            + "<samlp:Status><samlp:StatusCode Value=\"urn:oasis:names:tc:SAML:2.0:status:Success\"/></samlp:Status>"
            + $"<saml:Assertion ID=\"_assertion\" Version=\"2.0\" IssueInstant=\"{issueInstant}\">"
            + $"<saml:Issuer>{IdpIssuer}</saml:Issuer>"
            + "<saml:Subject><saml:NameID>alice</saml:NameID>"
            + "<saml:SubjectConfirmation Method=\"urn:oasis:names:tc:SAML:2.0:cm:bearer\">"
            + $"<saml:SubjectConfirmationData Recipient=\"https://jellyfin.example.invalid/sso/SAML/post/test\"{subjectExpiry}/>"
            + "</saml:SubjectConfirmation></saml:Subject>"
            + $"<saml:Conditions{notBefore}{notOnOrAfter}>{restrictions}</saml:Conditions>"
            + "</saml:Assertion>"
            + "</samlp:Response>";

        var document = new XmlDocument { PreserveWhitespace = true };
        document.LoadXml(xml);

        var manager = new XmlNamespaceManager(document.NameTable);
        manager.AddNamespace("saml", "urn:oasis:names:tc:SAML:2.0:assertion");
        manager.AddNamespace("samlp", "urn:oasis:names:tc:SAML:2.0:protocol");

        var signedElement = signedPart == SignedPart.Response
            ? document.DocumentElement
            : (XmlElement)document.SelectSingleNode("/samlp:Response/saml:Assertion", manager);

        var signedXml = new SignedXml(document) { SigningKey = signingKey ?? IdpKey };
        var reference = new Reference("#" + signedElement.GetAttribute("ID"));
        reference.AddTransform(new XmlDsigEnvelopedSignatureTransform());
        reference.AddTransform(new XmlDsigExcC14NTransform());
        signedXml.AddReference(reference);
        signedXml.ComputeSignature();

        // SAML places the signature right after the signed element's Issuer.
        var issuer = signedElement.SelectSingleNode("saml:Issuer", manager);
        signedElement.InsertAfter(document.ImportNode(signedXml.GetXml(), true), issuer);

        return document.OuterXml;
    }
}
