using AzureClub.Shared;

namespace Shared.Tests;

public class SyntheticDataTests
{
    [Theory]
    [InlineData("50412300014")]
    [InlineData("87470400251")]
    public void Pesel_from_specification_examples_is_formally_valid(string pesel) =>
        SyntheticData.IsValidPesel(pesel).ShouldBeTrue();

    [Theory]
    [InlineData("0001234562")]
    [InlineData("0004213371")]
    public void Nip_from_specification_examples_is_formally_valid(string nip) =>
        SyntheticData.IsValidNip(nip).ShouldBeTrue();

    [Fact]
    public void Iban_from_specification_example_has_valid_checksum()
    {
        SyntheticData.IsValidPolishIban("PL94000000001234567890123456").ShouldBeTrue();
        SyntheticData.IbanFromAccount("00000000", "1234567890123456").ShouldBe("PL94000000001234567890123456");
    }

    [Fact]
    public void Invalid_check_digit_is_rejected()
    {
        SyntheticData.IsValidPesel("50412300015").ShouldBeFalse();
        SyntheticData.IsValidNip("0001234563").ShouldBeFalse();
        SyntheticData.IsValidPolishIban("PL95000000001234567890123456").ShouldBeFalse();
    }

    [Fact]
    public void Generated_numbers_are_valid_and_unassigned()
    {
        var random = new Random(20261217);
        for (var i = 0; i < 200; i++)
        {
            var pesel = SyntheticData.Pesel(random);
            SyntheticData.IsValidPesel(pesel).ShouldBeTrue(pesel);
            // miesiąc + 40 = lata 2100–2199, rok dwucyfrowy 50–99 = 2150–2199
            int.Parse(pesel[2..4]).ShouldBeInRange(41, 52);
            int.Parse(pesel[..2]).ShouldBeInRange(50, 99);

            var nip = SyntheticData.Nip(random);
            SyntheticData.IsValidNip(nip).ShouldBeTrue(nip);
            nip.ShouldStartWith("000");

            var iban = SyntheticData.Iban(random);
            SyntheticData.IsValidPolishIban(iban).ShouldBeTrue(iban);
            iban.ShouldStartWith("PL");
            iban[4..12].ShouldBe("00000000");
        }
    }

    [Fact]
    public void Same_seed_produces_same_data()
    {
        string[] Series(int seed)
        {
            var random = new Random(seed);
            return [SyntheticData.Pesel(random), SyntheticData.Nip(random), SyntheticData.Iban(random), SyntheticData.Phone(random)];
        }

        Series(20261217).ShouldBe(Series(20261217));
        Series(20261217).ShouldNotBe(Series(1));
    }

    [Fact]
    public void Phone_and_email_use_reserved_ranges()
    {
        SyntheticData.Phone(new Random(1)).ShouldStartWith("+48 000 ");
        SyntheticData.Email("Żaneta", "Próbna").ShouldBe("zaneta.probna@example.com");
    }
}
