namespace KD_Restaurant.Options;

public sealed class VnpayOptions
{
    public bool Enabled { get; set; }
    // Explicit graduation-demo exception; the service also requires Development + Sandbox.
    public bool SandboxDemo { get; set; }
    public string Environment { get; set; } = "Sandbox";
    public VnpayEndpointOptions Sandbox { get; set; } = new();
    public VnpayEndpointOptions Production { get; set; } = new();
    public int TimeoutMinutes { get; set; } = 15;
    public bool QueryDrEnabled { get; set; }
    public bool RefundEnabled { get; set; }
    public string QueryDrServerIp { get; set; } = "";
    // Explicit localhost demo only; never used in Production VNPAY configuration.
    public bool AllowLocalhostSandboxReturn { get; set; }
}
public sealed class VnpayEndpointOptions
{
    public string PaymentUrl { get; set; } = "";
    public string ReturnUrl { get; set; } = "";
    public string IpnUrl { get; set; } = ""; // Merchant registers this server-to-server URL with VNPAY.
    public string TmnCode { get; set; } = "";
    public string HashSecret { get; set; } = "";
}
