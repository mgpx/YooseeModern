# Yoosee Modern

Cliente Windows em WPF para login por QR Code, listagem de câmeras e visualização ao vivo. A ponte C++/CLI integra o aplicativo ao SDK IoTVideo PC.

## Requisitos

- Windows x64.
- .NET 10 SDK e destino WPF.
- Visual Studio 2022 com ferramentas C++ para desktop e suporte a C++/CLI para .NET.
- SDK IoTVideo PC x64 obtido por uma fonte autorizada. Os binários do SDK não são versionados neste repositório.
- Runtime x64 do Visual C++ na máquina de execução.

## Compilar

Informe a pasta do SDK, que deve conter `Bin\IotVideoSDK.dll`, `Bin\IotVideoSDK.lib`, `IotVideoSDK\interface` e `IotVideoDemo`:

```powershell
.\Build-YooseeModern.ps1 -Configuration Release -IoTVideoSdkRoot 'C:\caminho\para\IoTVideo-PC'
```

Se a pasta estiver em `vendor\IoTVideo-PC` ou ao lado desta pasta do repositório, o script tenta encontrá-la automaticamente. Os binários do SDK são ignorados pelo Git; obtenha-os separadamente e confirme os termos de distribuição antes de compartilhá-los.

## Credenciais locais

As credenciais do aplicativo estão incorporadas ao cliente. Na inicialização, o aplicativo define `YOOSEE_APP_ID` e `YOOSEE_APP_TOKEN` apenas no ambiente do próprio processo, substituindo valores herdados. Não é necessário configurar essas variáveis manualmente.

A sessão de usuário autorizada é salva localmente e protegida com DPAPI do Windows.

## Recursos

- Login por QR Code e consulta da autorização.
- Listagem de dispositivos da conta.
- Vídeo ao vivo pelo SDK PC.
- Comandos PTZ e reprodução do áudio recebido.
- Controles de mute e início/fim da sessão de intercom. O envio efetivo do microfone ainda depende de um encoder compatível com o modelo da câmera.

O login depende dos endpoints Yoosee e da aceitação das credenciais de aplicativo pelo serviço. O cliente não inclui o executável nem os PDBs do Yoosee original.

## Testes do QR Code

Execute `dotnet run --project YooseeModern.Tests/YooseeModern.Tests.csproj`. O executor retorna código diferente de zero em caso de falha. Os cenários usam respostas HTTP simuladas, sem acessar o serviço.

Quando a URL de consulta é rejeitada, a mensagem informa sua classificação e, quando reconhecido, o esquema. O conteúdo do endereço, os parâmetros e os tokens são omitidos. Esse diagnóstico permite investigar a resposta real ao tentar gerar um QR Code na interface.

URLs de consulta retornadas com HTTP são convertidas para HTTPS, preservando o destino, o caminho e os parâmetros. A porta HTTP padrão é substituída pela porta HTTPS padrão; portas explícitas não padrão são preservadas. Não há tentativa alternativa por HTTP e a validação do certificado permanece ativa. A compatibilidade do servidor com HTTPS precisa ser confirmada na execução real.

## Consulta do QR Code e lista de câmeras

O servidor retém a consulta do QR Code até haver autorização; sem ela, responde HTTP 504 após cerca de 60 segundos. Por isso a consulta usa como prazo a validade do QR Code, e falhas temporárias são repetidas até a autorização ou a expiração. As demais chamadas têm prazo de 20 segundos.

A lista de câmeras é assinada como no Yoosee original (`Core/RequestSigner.cs`). Só os 96 primeiros caracteres do `accessToken` são enviados; os 32 seguintes formam a chave HMAC-SHA1. A sessão local guarda o token completo.

## Log de diagnóstico

Marque "Registrar log" na parte inferior da janela antes de gerar o QR Code. A opção começa desligada a cada execução. Os arquivos ficam em `%LOCALAPPDATA%\YooseeModern\logs`, um por dia, e podem ser abertos pelo botão "Abrir pasta de logs". Eles registram etapa, host e caminho, status HTTP, duração, código e mensagem do serviço e nomes dos campos recebidos. Tokens, assinatura, parâmetros e identificadores de conta e de câmera são omitidos.

## Vídeo ao vivo e versão do SDK

A ponte usa a `IotVideoSDK.dll` de 7.926.784 bytes (compilada em 06/06/2024) que acompanha o Yoosee. A versão pública de 2020 não serve: procura as câmeras em outro servidor e tem outra interface. Como não há cabeçalho público da versão nova, a compilação usa uma cópia local em `vendor/IoTVideo-PC` com o de 2020 ajustado às funções exportadas pela DLL, listadas em `Bin/IotVideoSDK.def`. Essa pasta não é versionada, por conter código de terceiros; quem clonar o projeto precisa obter o SDK e fazer o mesmo ajuste. Para recriar a `.lib`:

```powershell
lib /machine:x64 /def:IotVideoSDK.def /out:IotVideoSDK.lib
```

O SDK só abre câmeras depois que o servidor informa estado 1 (online). O estado 3 indica que a sessão foi encerrada por outro login da conta, como no Yoosee do PC; nesse caso é preciso gerar outro QR Code. A lista de câmeras pode continuar funcionando mesmo com a sessão de vídeo encerrada.

O SDK escreve diagnósticos na saída padrão, inclusive o token de acesso. Não redirecione a saída do aplicativo para arquivo.

## Interface

- **Entrar:** o QR Code aparece sozinho e se renova até 5 vezes.
- **Câmeras:** grades de 1, 2, 4, 6 e 8. Um clique seleciona a câmera, e a barra de baixo vale só para ela.
- **Atalhos:** `1` a `8` selecionam, setas movem a câmera, `M` liga o som, `F11` abre a tela cheia e `Esc` volta.
- **Qualidade:** a grade usa SD (640x360); a câmera ampliada ou sozinha usa HD.
- **Preferências:** ficam em `%LOCALAPPDATA%\YooseeModern\settings.json`, separadas da sessão criptografada.
- **Temas:** cada arquivo de `YooseeModern/Themes` é um tema. Para criar outro, copie um deles, mude `ThemeName` e as cores e recompile.
- **Demonstração:** `YooseeModern.exe --demo` abre câmeras fictícias, sem conta, sem rede e sem gravar preferências.

## Licença

O código próprio deste projeto é distribuído sob a licença MIT; veja [LICENSE](LICENSE).

A licença não cobre o conteúdo de `vendor/`, o SDK IoTVideo nem a marca Yoosee, que pertencem aos respectivos titulares e seguem seus próprios termos.
