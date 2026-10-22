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

Configure as credenciais do aplicativo Yoosee como variáveis de ambiente na sessão do PowerShell. Não as salve no código nem no repositório:

```powershell
$env:YOOSEE_APP_ID = 'seu-app-id'
$env:YOOSEE_APP_TOKEN = 'seu-app-token'
```

Inicie o executável ou o projeto a partir dessa sessão para que o processo receba as variáveis. A sessão de usuário autorizada é salva localmente e protegida com DPAPI do Windows.

## Recursos

- Login por QR Code e consulta da autorização.
- Listagem de dispositivos da conta.
- Vídeo ao vivo pelo SDK PC.
- Comandos PTZ e reprodução do áudio recebido.
- Controles de mute e início/fim da sessão de intercom. O envio efetivo do microfone ainda depende de um encoder compatível com o modelo da câmera.

O login depende dos endpoints Yoosee e da aceitação das credenciais de aplicativo pelo serviço. O cliente não inclui o executável nem os PDBs do Yoosee original.
