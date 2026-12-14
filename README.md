<p align="center">
  <img src="assets/icon-256.png" width="96" alt="Ícone do FluidView">
</p>

<h1 align="center">FluidView</h1>

<p align="center">
  Uma visão de todas as janelas que <b>acompanha os seus dedos</b> no touchpad do Windows.<br>
  <i>A window overview for Windows that follows your fingers on the touchpad.</i>
</p>

---

No Windows, deslizar três dedos para cima abre a Visão de Tarefas de uma vez, sem meio-termo.
O FluidView troca isso por uma visão que se move junto com o gesto: suba devagar e as janelas
vão saindo do lugar e se organizando em grade na medida exata do movimento. Pare no meio e elas
param; desça e elas voltam. Ao soltar, uma mola termina o movimento na direção em que você ia.

## Recursos

- **Segue os dedos** de verdade, a cada quadro, sem "liga/desliga".
- **Miniaturas ao vivo** das janelas, desenhadas pelo próprio compositor do Windows (leve e sem atraso).
- **Animação sincronizada com a tela**, inclusive em monitores de 120 Hz ou mais.
- **Cartões com cantos arredondados e sombra**, no estilo do Windows 11.
- **Título da janela no hover**, com fade suave.
- **Áreas de trabalho no topo**, no estilo Spaces do Mac: miniaturas com o papel de parede e as janelas de cada área. Clique para trocar ou no **+** para criar uma nova.
- **Configurações**: sensibilidade do gesto, velocidade da animação, títulos e iniciar com o Windows.

## Requisitos

- Windows 10 ou 11 (64 bits).
- **Touchpad de precisão** (a maioria dos notebooks recentes). Confira em
  Configurações › Bluetooth e dispositivos › Touchpad: deve aparecer
  "Seu dispositivo tem um touchpad de precisão".

## Instalação

1. Baixe o `FluidView.exe` na página de [Releases](../../releases/latest).
2. Coloque-o numa pasta fixa (por exemplo `C:\Users\<você>\AppData\Local\Programs\FluidView`) e abra.
   Não precisa instalar nada: o arquivo já traz tudo o que precisa.
3. **Desligue o gesto de três dedos do próprio Windows**, senão os dois disputam o mesmo movimento:
   Configurações › Bluetooth e dispositivos › Touchpad › Gestos com três dedos ›
   *Gestos de passar o dedo* › **Nada**.
   O FluidView avisa na primeira vez se isso ainda estiver ligado.
4. Opcional: nas Configurações do FluidView, marque **Iniciar com o Windows**.

> O Windows SmartScreen pode avisar que o app é de um "editor desconhecido", porque o executável
> não é assinado digitalmente. Clique em *Mais informações › Executar assim mesmo*.

## Como usar

| Gesto / ação | O que faz |
| --- | --- |
| Três dedos para cima (devagar ou rápido) | Abre a visão, acompanhando os dedos |
| Três dedos para baixo | Fecha a visão |
| Clicar numa janela | Vai para ela |
| Clicar fora ou `Esc` | Fecha |
| Clique no ícone da bandeja | Abre a visão |
| Botão direito no ícone | Configurações, Sobre e Sair |

Os gestos de quatro dedos do Windows (trocar de área de trabalho) continuam funcionando normalmente.

## Limitações conhecidas

- Mostra as janelas do monitor principal e da área de trabalho atual.
- Não dá para arrastar janelas entre áreas de trabalho (o Windows não permite isso a outros programas); use Win+Tab para isso.
- Janelas minimizadas não aparecem.

## Compilar a partir do código

Requer o [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
git clone https://github.com/augustodorea/FluidView.git
cd FluidView
dotnet run --project src/FluidView
```

Para gerar o executável único, igual ao da página de Releases:

```powershell
dotnet publish src/FluidView -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o publish
```

### Como funciona

- **Touchpad**: lê os contatos crus do touchpad de precisão via *Raw Input* (HID, página de
  digitalizadores), também com o app em segundo plano.
- **Janelas**: cada janela vira uma miniatura ao vivo do DWM (`DwmRegisterThumbnail`); mover e
  redimensionar miniaturas não custa redesenho.
- **Animação**: um passo de mola criticamente amortecida por quadro, sincronizado com o compositor
  (`DwmFlush`).

## Licença

[MIT](LICENSE)
