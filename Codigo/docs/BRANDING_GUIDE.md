# Guía de branding

## Originales inmutables

| Archivo | SHA-256 | Uso |
|---|---|---|
| `logo-horizontal-principal.png` | `18FEF103803A7D802F6AA2CE687C98C4366860E7E9E9A9393755567FE5B3F9DF` | Cabecera integrada del asistente y shell principal |
| `icono-app-cuadrado.png` | `F466ED4951DA4842EC1DC925D211DD6C6E5EAA57011134B995B63EAF7CC8B879` | Fuente del icono Windows |
| `splash-startup.png` | `3CD69A10955E6BEAE07EC9955106C4843A8E0E35BEA12E9C9ED0B2747145CC5B` | Bienvenida; nunca progreso real |
| `hero-modo-consola.png` | `0C6AE3A3E860BD3505E35FE5DF5B6BB8D14C5A150CB8BCC04783D7FE2DF16D5E` | Preview/referencia Fullscreen |
| `avatar-tile-logo.png` | `4D605D2680E2869FD579A10266D61A925FA604BF440AB7B1D460698CCDFCD5AD` | Tiles y placeholders |

Paleta: `#00B2FF`, `#1A3CFF`, `#7A2CFF`, `#FF28D6`, `#0B0F1A`, `#161B2B`, blanco. Tipografía Segoe UI. El neón se reserva a foco, selección y acciones primarias.

La identidad actual usa exclusivamente los recursos oficiales de `Assets/Branding/SynCore`; `syncore-app.ico` se integra mediante `ApplicationIcon` y como icono de ventanas.

No deformar: conservar proporción con `Stretch=Uniform`, margen y contraste. No recortar logotipo ni recolorear originales. Hero y splash son referencias visuales; no sustituyen controles WPF ni estados funcionales.

## Pulido visual 0.1.2

El logo horizontal se compone sobre `BrandHeroBrush` en una superficie WPF redondeada con borde y sombra discretos; no se recorta, recolorea ni duplica en el contenido. El sidebar reserva `avatar-tile-logo.png` a un tile compacto y la vista Acerca de reutiliza ese avatar para no competir con la cabecera principal.

`splash-startup.png` se presenta como `ImageBrush` con `Stretch=Uniform`, overlay oscuro en los bordes y etiqueta explícita de recurso decorativo. El progreso incluido en el PNG nunca representa un estado funcional.

El stepper usa cian solo para el paso activo, verde tenue para completados y texto gris azulado para pendientes. Los cinco recursos originales conservan sus hashes y no se creó ningún derivado nuevo.

## Sistema visual 0.1.1

`Themes/Colors.xaml`, `Brushes.xaml`, `Typography.xaml`, `Controls.xaml` y `SynCoreTheme.xaml` centralizan la apariencia. Las vistas consumen recursos, no colores literales. Se definen superficies, bordes, texto, foco, hover, pulsado, selección, error, warning, success, Dry Run, Mock y Not Implemented.

Los estilos globales cubren ventanas, botones/toggles, inputs, selectores, listas, tabs, grids, contenedores, scroll, progreso, menús, tooltips, tarjetas y navegación. El cian intenso se reserva al foco/selección/acción primaria; el contenido normal usa superficies oscuras y texto blanco o gris azulado.

La barra nativa permanece funcional y recibe modo oscuro/color de DWM después de crear el HWND. Si un atributo no está disponible, se registra y la ventana continúa. El tema 0.1.1 es una base coherente, no el diseño definitivo del modo consola.
