# Prueba manual de bandeja e inicio — Game Sync Hub v0.3.14

No accede ni modifica Google Drive. No uses todavía los botones de migración.

## Fase A — Doble clic

1. Abrir Game Sync Hub v0.3.14.
2. Confirmar una ventana y un icono en la bandeja.
3. Hacer doble clic izquierdo en el icono.
4. Confirmar que la ventana se oculta y desaparece de la barra de tareas.
5. Hacer doble clic otra vez.
6. Confirmar que aparece la misma ventana, con su tamaño, posición y estado anteriores.
7. Repetir varias veces, también con la ventana maximizada y situada en otro monitor.
8. Confirmar que nunca aparecen otra ventana, otro proceso agente ni otro icono.

PUNTO DE PARADA: no continuar si aparece un duplicado o si un clic simple compite con el doble clic.

## Fase B — Minimizar

1. Confirmar en Ajustes que `Minimizar a la bandeja` está activado.
2. Pulsar minimizar.
3. Confirmar que la ventana desaparece de la barra de tareas y de Alt+Tab.
4. Confirmar que permanece un único icono en la bandeja.
5. Hacer doble clic en el icono.
6. Confirmar que se restaura la misma ventana.
7. Desactivar temporalmente `Minimizar a la bandeja`, minimizar y confirmar el comportamiento normal de Windows.

## Fase C — Ajustes aislados

1. Abrir `Ajustes > Inicio y segundo plano`.
2. Comprobar que `Iniciar Game Sync Hub con Windows` está desactivado inicialmente.
3. Comprobar que `Minimizar a la bandeja` está activado.
4. Activar `Iniciar Game Sync Hub con Windows` únicamente dentro del entorno de prueba autorizado.
5. Activar `Iniciar minimizado en la bandeja`.
6. Cerrar y reabrir el modo de prueba.
7. Verificar la persistencia de las tres opciones y del aviso de primera ocultación.
8. Si aparece `El inicio con Windows necesita repararse`, revisar la ruta y usar `Reparar inicio automático` solo en el entorno de prueba.

## Fase D — Inicio real

PUNTO DE PARADA OBLIGATORIO: no activar, reparar ni modificar el inicio real de Windows hasta recibir autorización expresa del usuario.

Cuando exista autorización:

1. Activar `Iniciar Game Sync Hub con Windows`.
2. Confirmar `Iniciar minimizado en la bandeja`.
3. Cerrar sesión o reiniciar Windows de forma controlada.
4. Confirmar un agente, un icono y ninguna ventana principal.
5. Hacer doble clic y confirmar que aparece una sola ventana.
6. Desactivar el ajuste y confirmar que únicamente desaparece la entrada propiedad de Game Sync Hub.

El inicio real con Windows no se considera validado hasta completar esta fase manual.
