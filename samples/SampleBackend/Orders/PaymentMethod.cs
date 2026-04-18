using System.Text.Json.Serialization;

namespace SampleBackend.Orders;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(CardPayment), typeDiscriminator: "card")]
[JsonDerivedType(typeof(CashPayment), typeDiscriminator: "cash")]
[JsonDerivedType(typeof(WalletPayment), typeDiscriminator: "wallet")]
public abstract record PaymentMethod;

public sealed record CardPayment(string Brand, string Last4) : PaymentMethod;

public sealed record CashPayment() : PaymentMethod;

public sealed record WalletPayment(string Provider) : PaymentMethod;
