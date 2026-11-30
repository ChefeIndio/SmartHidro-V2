using System;
using Autodesk.Revit.DB;

namespace BahrHidro.Revit
{
    /// <summary>O Revit desfez a transação (falha sem resolução, preprocessador de falhas ou cancelamento): nada foi gravado.</summary>
    public sealed class OperacaoRevertidaException : InvalidOperationException
    {
        public OperacaoRevertidaException(string mensagem) : base(mensagem) { }
    }

    public static class TransacaoExtensions
    {
        /// <summary>
        /// Faz o Commit e falha de forma explícita se o Revit reverteu a transação.
        /// Antes, 40+ pontos ignoravam o status devolvido por <c>Commit()</c>: após uma reversão o plugin seguia como se tivesse gravado
        /// (contagens, mensagem de sucesso e tags apontando para elementos que já não existiam).
        /// </summary>
        public static void ConfirmarOuFalhar(this Transaction tx)
        {
            string nome = SafeNome(tx);
            var estado = tx.Commit();
            if (estado == TransactionStatus.Committed) return;
            RelatorioOperacao.RegistrarReversaSeAusente(nome);
            throw new OperacaoRevertidaException($"O Revit reverteu a transação \"{nome}\" ({estado}); nenhuma alteração desta etapa foi gravada. Veja o relatório da operação e o log em %APPDATA%\\BahrHidro\\Logs.");
        }

        private static string SafeNome(Transaction tx)
        {
            try { return tx.GetName(); } catch (Autodesk.Revit.Exceptions.InvalidOperationException) { return "Smart Hidro"; }
        }
    }
}
