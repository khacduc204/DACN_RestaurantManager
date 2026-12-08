namespace KD_Restaurant.Services.Models;

// One-step captureWallet only. Never use this classification without authenticated gateway data.
// https://developers.momo.vn/v3/docs/payment/api/result-handling/resultcode/
public static class MomoResultCodes
{
    public static bool IsSuccess(int? code) => code is 0 or 9000;
    public static bool IsFinalFailure(int? code) => code is 98 or 99 or 1001 or 1002 or 1003 or 1004 or 1005 or
        1006 or 1007 or 1017 or 1026 or 2019 or 4001 or 4002 or 4100;
}
