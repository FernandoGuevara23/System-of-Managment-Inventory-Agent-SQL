using System.Text.Json.Nodes;
namespace TRG2._0_VNET.Services;

public sealed partial class CartasService
{
    public async Task<(JsonObject Snapshot, string Filename, byte[]? Signed)> PreviousParticipantPdf(int id, string payroll, int cycle, bool original, CancellationToken token)
    {
        var c = await Find(id);
        var person = Participant(ReadDelivery(c), payroll);
        var cycles = person["ciclos_anteriores"] as JsonArray;
        if (cycles == null || cycle < 1 || cycle > cycles.Count || cycles[cycle - 1] is not JsonObject archived)
            throw new CartaException("No existe esa participación anterior.", 404);
        if (archived["pdf_snapshot"] is not JsonObject snapshot)
            throw new CartaException("No están disponibles los datos del documento anterior.", 409);
        byte[]? bytes = null;
        if (!original && HasStoredSignedPdf(archived))
            bytes = await signedFiles.Read(S(archived["firma_archivo"]?["archivo_guardado"]), S(archived["firma_archivo"]?["sha256"]), token);
        return ((JsonObject)snapshot.DeepClone(), S(archived["nombre_archivo"]), bytes);
    }
}
