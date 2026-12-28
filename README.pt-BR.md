# Yoosee Modern

[English](README.md) | **Português**

Cliente não oficial para Windows das câmeras Yoosee: vídeo ao vivo, gravações do cartão SD e linha do tempo com movimentos. Feito em WPF com .NET 10 e uma ponte C++/CLI para o SDK IoTVideo PC.

> Este projeto não tem vínculo com a Yoosee nem com a Gwell/GWTimes, e não é endossado por elas. Use apenas com câmeras da sua própria conta.

![Vídeo ao vivo com quatro câmeras](docs/images/live-view.png)

## Por que este projeto?

O Yoosee original para PC vivia travando comigo, e usar não era muito legal. Então fiz uma alternativa mais fluida e simples para ver minhas câmeras e achar o que importa nas gravações.

## Recursos

- **Login** lendo um QR Code com o aplicativo Yoosee do celular.
- **Vídeo ao vivo** em grades de 1, 2, 4, 6 ou 8 câmeras, com tela cheia, áudio e controle PTZ.
- **Gravações do cartão SD**, com calendário, lista de trechos e linha do tempo de 24 horas.
- **Movimentos destacados** na linha do tempo, com foto ao passar o mouse e botões de anterior e próximo.
- **Zoom na linha do tempo**, do dia inteiro até 10 minutos.
- **Dois temas** e um **modo de demonstração** que dispensa conta e câmera.

## Capturas de tela

Todas as imagens são do modo de demonstração, com câmeras fictícias.

**Gravações com os movimentos destacados na linha do tempo**

![Tela de gravações com marcas de movimento na linha de 24 horas](docs/images/motion-timeline.png)

**Linha do tempo aproximada**

![Linha do tempo aproximada em cerca de três horas](docs/images/timeline-zoom.png)

**Tema azul**

![Vídeo ao vivo no tema azul](docs/images/blue-theme.png)

## SDK utilizado

O vídeo usa o SDK IoTVideo PC, da GWTimes: **https://github.com/GWTimes/IoTVideo-PC**

- **A versão pública não basta.** Aquele repositório é de 2020; a DLL dele procura as câmeras em outro servidor e tem outra interface. Este projeto usa a `IotVideoSDK.dll` mais nova (7.926.784 bytes, compilada em 06/06/2024), que acompanha o Yoosee para PC.
- **O cabeçalho precisa de ajustes.** Não há cabeçalho público da DLL nova, então a compilação usa o de 2020 adaptado às funções que ela exporta. Veja [Preparar o SDK](#preparar-o-sdk).
- **O SDK não está incluído.** O repositório dele não informa uma licença. Obtenha-o separadamente e confira os termos antes de redistribuir.

## Requisitos

- Windows x64
- SDK do .NET 10
- Visual Studio 2022 com ferramentas C++ para desktop e suporte a C++/CLI para .NET
- SDK IoTVideo, preparado como descrito abaixo
- Runtime x64 do Visual C++ na máquina que vai executar o aplicativo

## Preparar o SDK

1. Baixe o [GWTimes/IoTVideo-PC](https://github.com/GWTimes/IoTVideo-PC) em `vendor\IoTVideo-PC`.
2. Substitua `Bin\IotVideoSDK.dll` pela versão mais nova descrita acima.
3. Crie um arquivo `.def` com as funções que essa DLL exporta e recrie a `.lib` em um prompt de desenvolvedor do Visual Studio:

   ```powershell
   lib /machine:x64 /def:IotVideoSDK.def /out:IotVideoSDK.lib
   ```

4. Adapte `IotVideoSDK\interface\IoTVideoPlayer.h` a essas funções. As chamadas de que a ponte precisa estão em `VideoBridge/VideoBridge.cpp`. As gravações e o histórico de movimentos também precisam de:

   ```cpp
   struct PlaybackNode    { uint64_t startTime; uint64_t endTime; std::string recordType; };
   struct PLaybackMessage { std::string deviceId; std::vector<PlaybackNode> nodes; };
   struct RecordDateList  { std::string deviceId; std::vector<uint64_t> dates; };

   // Em IoTVideoSdk:
   unsigned int sendServiceMesg(std::string topic, std::string message);
   void addSendServiceRespListener(std::function<void(unsigned int, unsigned short, void*, unsigned int)> fn);
   ```

## Compilar

```powershell
.\Build-YooseeModern.ps1 -Configuration Release
```

Se o SDK estiver em outra pasta, acrescente `-IoTVideoSdkRoot 'C:\caminho\para\IoTVideo-PC'`. O aplicativo fica em `YooseeModern\bin\Release\net10.0-windows`.

Para ver a interface com câmeras fictícias, sem conta e sem rede:

```powershell
.\YooseeModern\bin\Release\net10.0-windows\YooseeModern.exe --demo
```

## Atalhos

**Ao vivo**

- `1` a `8`: selecionar a câmera
- Setas: mover a câmera
- `M`: som
- `F11`: tela cheia
- `Esc`: voltar

**Gravações**

- `Espaço`: tocar ou pausar
- `←` / `→`: pular 10 segundos
- `P` / `N`: movimento anterior ou próximo
- Roda do mouse, `+` / `-`: zoom na linha do tempo
- Arrastar, ou `Shift` + roda: mover a linha do tempo
- `0`: mostrar o dia inteiro
- `M`: som
- `Esc`: voltar ao vivo

## Limitações conhecidas

- **Serviços não oficiais:** o login, a lista de câmeras e o histórico de movimentos dependem dos servidores do Yoosee e podem parar se eles mudarem.
- **Uma sessão por vez:** entrar na mesma conta em outro cliente de PC pode encerrar a sessão de vídeo. Leia um novo QR Code para reconectar.
- **Histórico de movimentos:** o servidor guarda cerca de 7 dias. Em datas mais antigas, só as câmeras que gravam por alarme mostram movimentos.
- **Início da reprodução:** as câmeras só começam em certos pontos da gravação. Uma gravação noturna começou 21 segundos antes do horário pedido.
- **Avanço rápido:** só 4x, com cerca de uma imagem por segundo. Às vezes congela, e o aplicativo reabre o vídeo.
- **Intercomunicador:** os controles existem, mas o envio do microfone ainda depende de um codificador compatível com a câmera.
- **Não implementado:** baixar ou apagar gravações e ler o cartão SD inserido no computador.

## Privacidade e segurança

- A sessão fica no seu computador, criptografada com a DPAPI do Windows.
- As fotos dos movimentos ficam só na memória.
- O log de diagnóstico começa desligado e omite tokens, assinaturas e identificadores de conta e de câmera.
- **Não redirecione a saída padrão do aplicativo para um arquivo:** o SDK escreve o token de acesso nela.

## Testes

```powershell
dotnet run --project YooseeModern.Tests/YooseeModern.Tests.csproj
```

Os testes usam respostas simuladas e dispensam conta, câmera e SDK. O código de saída é diferente de zero se algum falhar.

## Notas técnicas

- **Lista de câmeras:** as chamadas são assinadas como no cliente original (`Core/RequestSigner.cs`). Só os 96 primeiros caracteres do `accessToken` são enviados; os 32 seguintes formam a chave HMAC-SHA1.
- **QR Code:** o servidor segura a consulta até o login ser autorizado, ou responde HTTP 504 após cerca de 60 segundos. O aplicativo repete até o código vencer.
- **Conexão:** o SDK só abre câmeras depois que o servidor informa o estado 1 (online). O estado 3 indica que outro login encerrou a sessão.
- **Ritmo da reprodução:** o SDK toca gravações de 15 quadros por segundo cerca de 33% mais rápido. A ponte segura cada quadro até o horário dele (`FrameRenderer::setPaced`).
- **Consultas de gravações:** vão uma por vez, porque a resposta do SDK não identifica o pedido.
- **Temas:** cada arquivo em `YooseeModern/Themes` é um tema. Para criar outro, copie um arquivo, mude `ThemeName` e as cores e recompile.

## Licença

O código deste repositório está sob a [licença MIT](LICENSE). Ela não cobre o SDK IoTVideo, o conteúdo de `vendor/` nem o nome e a marca Yoosee, que pertencem aos respectivos titulares.
