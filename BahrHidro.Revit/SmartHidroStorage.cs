using System;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;

namespace BahrHidro.Revit
{
    /// <summary>
    /// Identidade dos elementos criados pelo Smart Hidro, guardada em Extensible Storage.
    ///
    /// Auditoria C9: a identidade (disciplina, papel, peso, UHC...) ficava apenas no parâmetro
    /// "Comentários", que o próprio plugin sobrescrevia (numeração de colunas, buchas, verificações)
    /// e que o usuário pode editar. Depois disso, ventilação virava esgoto, pesos voltavam ao padrão
    /// e a limpeza não reconhecia mais os tubos. Agora:
    ///   • GravarIdentidade grava o texto de identidade no storage (imutável para o usuário) e no comentário;
    ///   • GravarAnotacao acrescenta carimbos ao comentário preservando a identidade no storage;
    ///   • LerIdentidade lê o storage e, para modelos antigos, cai no comentário.
    /// O texto de identidade mantém o formato legado ("BahrHidro | VENT | ..."), então todos os
    /// leitores existentes continuam funcionando sem mudança de lógica.
    ///
    /// O VendorId do schema precisa ser igual ao VendorId do arquivo .addin ("BAHR").
    /// </summary>
    public static class SmartHidroStorage
    {
        // GUID FIXO do schema — nunca alterar (mudá-lo torna invisíveis os dados já gravados nos modelos).
        private static readonly Guid SchemaId = new("50be976c-f8ec-4a3f-8b47-96b359daad5c");
        private const string VendorId = "BAHR";
        private const string CampoIdentidade = "Identidade";
        private const string CampoVersao = "Versao";
        private const int VersaoAtual = 1;

        private static Schema? _schema;

        private static Schema ObterSchema()
        {
            if (_schema != null && _schema.IsValidObject) return _schema;

            _schema = Schema.Lookup(SchemaId);
            if (_schema != null) return _schema;

            var b = new SchemaBuilder(SchemaId);
            b.SetSchemaName("SmartHidroIdentidade");
            b.SetDocumentation("Identidade de elementos hidrossanitários criados pelo Smart Hidro BIM.");
            b.SetReadAccessLevel(AccessLevel.Public);
            b.SetWriteAccessLevel(AccessLevel.Vendor);
            b.SetVendorId(VendorId);
            b.AddSimpleField(CampoIdentidade, typeof(string));
            b.AddSimpleField(CampoVersao, typeof(int));
            _schema = b.Finish();
            return _schema;
        }

        /// <summary>True se o elemento tem identidade do Smart Hidro no storage.</summary>
        public static bool TemIdentidade(Element? e)
        {
            if (e == null || !e.IsValidObject) return false;
            var schema = Schema.Lookup(SchemaId);
            if (schema == null) return false;
            try
            {
                return e.GetEntity(schema).IsValid();
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException)
            {
                return false;
            }
        }

        /// <summary>
        /// Texto de identidade do elemento: storage primeiro; se ausente (modelo antigo), o comentário.
        /// Use no lugar de get_Parameter(ALL_MODEL_INSTANCE_COMMENTS).AsString() sempre que a
        /// intenção for reconhecer elementos do Smart Hidro.
        /// </summary>
        public static string LerIdentidade(Element? e)
        {
            if (e == null || !e.IsValidObject) return string.Empty;
            var schema = Schema.Lookup(SchemaId);
            if (schema != null)
            {
                try
                {
                    Entity ent = e.GetEntity(schema);
                    if (ent.IsValid())
                    {
                        string valor = ent.Get<string>(CampoIdentidade);
                        if (!string.IsNullOrEmpty(valor)) return valor;
                    }
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException)
                {
                    // Elemento que não aceita entidades: segue para o comentário
                }
            }
            return e.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.AsString() ?? string.Empty;
        }

        /// <summary>
        /// Grava a identidade (storage + comentário visível). Chamar dentro de transação.
        /// </summary>
        public static void GravarIdentidade(Element? e, string identidade)
        {
            if (e == null || !e.IsValidObject || string.IsNullOrEmpty(identidade)) return;

            GravarNoStorage(e, identidade);

            Parameter? p = e.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);
            if (p != null && !p.IsReadOnly)
                p.Set(identidade);
        }

        /// <summary>
        /// Escreve um comentário de anotação (carimbo de verificação, numeração...) SEM perder a identidade:
        /// se o elemento ainda não tem storage e o comentário atual é uma identidade do plugin, ela é
        /// preservada no storage antes da sobrescrita.
        /// </summary>
        public static void GravarAnotacao(Element? e, string comentario)
        {
            if (e == null || !e.IsValidObject) return;
            Parameter? p = e.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);
            if (p == null || p.IsReadOnly) return;

            if (!TemIdentidade(e))
            {
                string atual = p.AsString() ?? string.Empty;
                if (EhIdentidadeLegada(atual))
                    GravarNoStorage(e, atual);
            }
            p.Set(comentario);
        }

        /// <summary>
        /// Comentário pode ser sobrescrito pelo plugin? Sim se vazio ou se o elemento é do Smart Hidro
        /// (identidade preservada no storage). Comentários escritos pelo usuário em elementos próprios
        /// dele são preservados.
        /// </summary>
        public static bool PodeSobrescreverComentario(Element? e)
        {
            if (e == null) return false;
            string atual = e.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.AsString() ?? string.Empty;
            return string.IsNullOrWhiteSpace(atual) || TemIdentidade(e) || EhIdentidadeLegada(atual) || EhAnotacaoDoPlugin(atual);
        }

        public static bool EhIdentidadeLegada(string? comentario)
            => !string.IsNullOrEmpty(comentario) && comentario.StartsWith("BahrHidro", StringComparison.OrdinalIgnoreCase);

        private static bool EhAnotacaoDoPlugin(string comentario)
            => comentario.StartsWith("Coluna Vertical ", StringComparison.Ordinal) ||
               comentario.StartsWith("CONEXÃO C/ BUCHA", StringComparison.Ordinal) ||
               comentario.StartsWith("PONTO DE UTILIZAÇÃO C/ BUCHA", StringComparison.Ordinal) ||
               comentario.StartsWith("CX-", StringComparison.Ordinal);

        private static void GravarNoStorage(Element e, string identidade)
        {
            if (!e.Document.IsModifiable) return;
            try
            {
                var ent = new Entity(ObterSchema());
                ent.Set(CampoIdentidade, identidade);
                ent.Set(CampoVersao, VersaoAtual);
                e.SetEntity(ent);
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException ex)
            {
                // Elementos que não aceitam entidades (raros) continuam identificados pelo comentário.
                RelatorioOperacao.Registrar(ex, "Extensible Storage indisponível para o elemento", e.Id);
            }
        }
    }
}
