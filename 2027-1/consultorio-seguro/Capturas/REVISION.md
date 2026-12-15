# Revisión de capturas · 5 de octubre de 2026

18 imágenes de 1800 × 1125 producidas por Unity 6000.4.6f1. Ninguna es una imagen conceptual. Los archivos ORIGEN.txt y ORIGEN-RUNTIME.txt identifican el método; manifiesto-capturas.json conserva SHA-256.

Las vistas 01–11 usan cámara a 1,65 m; 12 es un corte elevado. Las vistas 13–18 usan la cámara del visitante durante la prueba automática, a 1,65 m sobre su origen (aproximadamente 1,68 m sobre piso por el controlador). El Canvas real se convierte temporalmente a ScreenSpaceCamera para capturarlo y se restablece después.

- [01 exterior](01-exterior.png)
- [02 acceso](02-acceso.png)
- [03 recepcion](03-recepcion.png)
- [04 espera](04-espera.png)
- [05 pasillo](05-pasillo.png)
- [06 clasificacion](06-clasificacion.png)
- [07 esterilizacion](07-esterilizacion.png)
- [08 materiales](08-materiales.png)
- [09 procedimientos](09-procedimientos.png)
- [10 radiografia](10-radiografia.png)
- [11 personal](11-personal.png)
- [12 corte superior](12-corte-superior.png)
- [13 inicio](13-inicio.png)
- [14 manual](14-manual.png)
- [15 pausa](15-pausa.png)
- [16 silueta dorada](16-silueta-dorada.png)
- [17 material en mano](17-material-en-mano.png)
- [18 cinco acciones de simulación completadas](18-cinco-practicas-completadas.png)

Inspección: recepción identificable desde acceso, rutas despejadas, materiales coherentes, equipo orientado, instrucciones sobre muros libres, contorno blanco/dorado y menús en español. La captura 18 registra cinco acciones de simulación completadas. El refinamiento incorpora mostrador redondeado, carpintería y emblema, tapicería clara, detalles de pasillo, sillones contorneados y complementos dentales. Se corrigieron brillos artificiales y la posición del mobiliario que impedía el recorrido.

Límites: equipo dental de geometría simplificada, iluminación global sin hornear y entorno urbano de contexto. El análisis de estas imágenes y las 7 pruebas aprobadas no equivalen a una caminata manual exhaustiva, un ensayo clínico o una medición de rendimiento.

## Actualización · 14 de diciembre de 2026

Las vistas 01–12 se renderizaron de nuevo con las mismas cámaras y ajustes de `ClinicBuilder.Views.cs`, sin volver a hornear las sondas de reflexión ni guardar la escena. Ahora muestran los cambios de noviembre y diciembre: botes de pedal y contenedores de punzocortantes, pacientes en Procedimientos y Radiografía, Clara (Convai) en la recepción y los carteles de los ODS. Las vistas 13–18 conservan su versión del 6 de octubre. `manifiesto-capturas.json` registra las nuevas sumas SHA-256 y la fecha de cada vista actualizada.
