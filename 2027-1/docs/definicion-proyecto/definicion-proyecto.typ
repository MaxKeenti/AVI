#import "portada-template.typ": portada

#show raw: set text(
  font: "Arial",
  weight: "medium",
  size: 1em,
)

#set text(
  font: "Arial",
  lang: "es",
  weight: "semibold",
)

#set page(
  paper: "us-letter",
  margin: (left: 3cm, top: 2.5cm, right: 2.5cm, bottom: 2.5cm),
  numbering: "1",
)

#let integrantes = (
  "Alatorre Fuentes Eduardo - 2023601658",
  "Cruz Cruz Guillermo - 2022601088",
  "Flores Roa Jorge Alejandro - 2022602815",
  "González Calzada Maximiliano - 2021601769",
  "Neri Mondragón Mónica - 2024600004",
  "Soto Soto Héctor - 2024601122",
)

#portada(
  "UNIDAD DE APRENDIZAJE", // titulo_carrera
  "Línea Curricular", // titulo_materia
  "EQUIPO", // titulo_practica
  "Periodo", // titulo_secuencia
  "Integrantes", // titulo_alumno
  "Secuencia", // titulo_profesorx
  "Profesora", // titulo_fecha
  "OPTATIVA III: Simuladores Virtuales", // carrera
  "Línea curricular:Simulación de Ambientes Virtuales", // materia
  "Equipo 7", // practica
  "2027 - 1", // secuencia
  integrantes, // alumnos
  "7NM78", // profesorx
  "Bustamante Tranquilino Rocío", // fecha
  encabezado: ("Plan 2021", "Ingeniería en Informática"),
  proyecto: "Prototipo de simulador para el manejo de Residuos Peligrosos Biológico-Infecciosos en un consultorio, enfocado a la capacitación en bioseguridad mediante un entorno 3D interactivo",
)

#pagebreak()
#set par(justify: true, leading: 1.4em)
#set heading(numbering: "1.")
#set list(indent: 1.5em)

#title("Definición del Proyecto - Equipo 7")

#show link: set text(fill: rgb("#336B75"))
#show link: it => underline(text(fill: rgb("#336B75"), it))


#block[
  #set text(size: 9pt)
  #set par(leading: .65em)
  #outline(title: "Índice", depth: 3)
]

#pagebreak()

= Nombre del prototipo simulador

Prototipo de simulador para el manejo de *Residuos Peligrosos Biológico-Infecciosos* en un consultorio, enfocado a la capacitación en bioseguridad mediante un entorno 3D interactivo.

= Planteamiento del problema

En cualquier consultorio se producen residuos de diferentes tipos mientras se atiende a los pacientes, algunos de estos residuos pueden ser peligrosos si no se separan y se tiran en el lugar correcto; por eso, las personas que estudian o trabajan en un consultorio necesitan saber cómo reconocerlos y en qué recipiente debe ir cada uno.

En México existe la *NOM-087-ECOL-SSA1-2002*, esta norma trata sobre el manejo de los Residuos Peligrosos Biológico-Infecciosos, el problema es que saber la norma en teoría no asegura que alguien pueda aplicarla cuando está en el consultorio. Muchas veces el aprendizaje se queda en lo teórico, se leen textos, se ven imágenes o se escuchan explicaciones, pero no hay oportunidad de practicar en un lugar parecido al real.

Tampoco sería buena idea hacer prácticas con residuos reales, esto implica riesgos para los estudiantes y el personal, se necesitarían materiales que no siempre están disponibles.

De ahí surge la idea de crear un simulador 3D de un consultorio con `Unity`. La idea es que el usuario pueda moverse por ese espacio virtual, así podrá encontrar distintos residuos y saber en qué contenedor debe tirarlos, de esta manera, practica de forma segura y sin tocar materiales reales.

= Marco teórico

== Residuos Peligrosos Biológico-Infecciosos

Los *Residuos Peligrosos Biológico-Infecciosos* (`RPBI`) son los materiales generados durante la atención de la salud que contienen o pueden contener agentes biológico-infecciosos capaces de causar efectos nocivos a la salud y al ambiente. No todo lo que se desecha en un consultorio es peligroso: a nivel internacional se estima que cerca del *85 %* de los residuos de la atención sanitaria son comparables a la basura doméstica y que el *15 %* restante es peligroso por ser infeccioso, químico o radiactivo @who2014safe. Por eso, el punto clave no es tratar todo como peligroso, sino separar correctamente.

La *NOM-087-ECOL-SSA1-2002* agrupa los RPBI en cinco tipos @semarnat2003clasificacion:

- *Sangre:* la sangre y sus componentes en forma líquida, así como sus derivados no comerciales.

- *Cultivos y cepas:* los generados en laboratorios de diagnóstico e investigación y los utensilios usados para manipularlos.

- *Patológicos:* tejidos, órganos y partes que se remueven durante procedimientos, así como muestras para análisis.

- *No anatómicos:* materiales de curación empapados, saturados o goteando sangre o ciertos fluidos corporales, recipientes desechables con sangre líquida, entre otros.

- *Objetos punzocortantes:* los que estuvieron en contacto con humanos o animales o sus muestras, como agujas, hojas de bisturí, lancetas y navajas.

La norma también establece que la separación se haga *en el lugar donde se generan* los residuos y define el envase de cada tipo por su color y material: *bolsa roja* para residuos no anatómicos sólidos, *bolsa amarilla* para patológicos sólidos y *recipiente rígido rojo* de polipropileno para punzocortantes @semarnat2003clasificacion. Esta asociación entre tipo de residuo, color y recipiente es el conocimiento central que practica el simulador.

Una separación incorrecta tiene dos costos: un RPBI que termina en la basura común expone a quienes la manejan, y un residuo común depositado en una bolsa roja se trata como peligroso sin necesidad, lo que aumenta el volumen y el costo de su tratamiento @who2014safe.

== Bioseguridad en el consultorio odontológico

La *bioseguridad* es el conjunto de medidas que protegen al personal, a los pacientes y al ambiente de los riesgos biológicos de la atención. En odontología estos riesgos son frecuentes, ya que los procedimientos generan contacto con sangre y saliva, aerosoles y el uso constante de instrumental punzocortante. La *NOM-013-SSA2-2015* establece, entre otras medidas, el uso de barreras de protección como guantes, y una secuencia de limpieza y esterilización del instrumental reutilizable @salud2016bucales.

De ahí que en el consultorio convivan dos rutas distintas para los objetos que se usan:

- *Desecho:* los materiales de un solo uso se clasifican y se depositan en el recipiente que les corresponde.

- *Reprocesamiento:* el instrumental reutilizable se limpia, se inspecciona, se empaqueta y se esteriliza para volver a usarse.

Confundir estas rutas es un error común, por eso el simulador las presenta por separado en las acciones de clasificación y de esterilización.

== La simulación como estrategia de aprendizaje

Gaba define la simulación como una *técnica*, no una tecnología, que reemplaza o amplifica experiencias reales con experiencias guiadas que reproducen aspectos importantes del mundo real de forma interactiva @gaba2004future. En el área de la salud se usa para practicar tareas que serían riesgosas, costosas o poco frecuentes si se hicieran con pacientes o materiales reales.

Una revisión sistemática sobre simulación médica identificó las características que más se relacionan con un aprendizaje efectivo; entre ellas destacan la *retroalimentación*, la *práctica repetitiva*, un *entorno controlado* donde equivocarse no tiene consecuencias y *resultados de aprendizaje claramente definidos* @issenberg2005features. Estas características se reflejan en el diseño del simulador: cada acción de simulación tiene una meta concreta, se puede reiniciar y responde a cada decisión del usuario.

El enfoque también se apoya en el *aprendizaje experiencial* de Kolb, que describe el aprendizaje como un ciclo de cuatro etapas @kolb1984experiential:

- *Experiencia concreta:* el usuario toma un residuo dentro del consultorio virtual.

- *Observación reflexiva:* revisa el resultado y la explicación que le da el sistema.

- *Conceptualización abstracta:* relaciona el caso con la regla de la norma.

- *Experimentación activa:* aplica la regla con el siguiente residuo o al repetir la sala.

Por último, la *práctica deliberada* señala que la competencia se desarrolla con tareas bien definidas, retroalimentación inmediata y oportunidades de repetir y corregir @ericsson2004deliberate, lo que justifica que el simulador permita repetir cada acción de simulación tantas veces como sea necesario.

== Retroalimentación y elementos de juego

Hattie y Timperley explican que una retroalimentación útil responde tres preguntas: hacia dónde se va, cómo se va y qué sigue @hattie2007power. En el simulador, los pasos de cada sala indican la meta, el mensaje de acierto o error indica cómo se va y la explicación del destino correcto indica qué hacer en el siguiente intento.

La *gamificación* es el uso de elementos de diseño de juegos en contextos que no son juegos @deterding2011gamification. El simulador incorpora algunos de estos elementos, como puntos, contadores de aciertos y errores, y un aviso de sala completada, para que el usuario pueda medir su desempeño. Al mismo tiempo, el proyecto se ubica dentro de los *juegos serios*, que son juegos cuyo propósito principal es educar o capacitar, no entretener @michael2006serious.

== Entornos virtuales, inmersión y presencia

Slater y Wilbur distinguen dos conceptos @slater1997framework:

- *Inmersión:* lo que la tecnología ofrece de forma objetiva, como el campo de visión, la resolución o la capacidad de seguir los movimientos del usuario.

- *Presencia:* la sensación subjetiva de "estar ahí" dentro del entorno virtual.

Un simulador de escritorio en primera persona tiene un nivel de inmersión menor que un casco de realidad virtual, pero puede generar presencia si el entorno responde de forma creíble a las acciones del usuario. Por eso el proyecto cuida las proporciones reales del espacio, la cámara a la altura de los ojos, la física de los objetos y las animaciones del equipo.

La *realidad aumentada*, que se plantea como ampliación futura del proyecto, se ubica dentro del continuo de realidad mixta propuesto por Milgram y Kishino, que va del entorno completamente real al completamente virtual @milgram1994taxonomy. En ella, los elementos virtuales se agregan sobre el entorno real en lugar de reemplazarlo.

== Motores de videojuego y representación visual

Un *motor de videojuego* es un software que reúne, en una sola herramienta, el renderizado, la física, el audio, la entrada del usuario y la lógica de la aplicación. En `Unity`, una escena se compone de objetos (`GameObjects`) a los que se agregan componentes; por ejemplo, un `Rigidbody` le da masa y gravedad a un objeto, un `Collider` define su forma para las colisiones y un `Animator` controla sus animaciones.

Para la apariencia de los materiales se usa el *renderizado basado en física* (`PBR`), que calcula cómo la luz interactúa con cada superficie a partir de propiedades como el color base, la rugosidad y el relieve, de modo que madera, acero, cerámica o vinilo se vean distintos bajo la misma iluminación @pharr2016physically. El proyecto utiliza la `Universal Render Pipeline` de Unity, que implementa este modelo de materiales.

== Personajes no jugables y agentes conversacionales

Un *personaje no jugable* (`NPC`) es un personaje del entorno virtual que no controla el usuario. Tradicionalmente sus respuestas se escriben de antemano; en cambio, los *agentes conversacionales* combinan reconocimiento de voz, modelos de lenguaje y síntesis de voz para responder en lenguaje natural a lo que el usuario dice. Plataformas como `Convai` ofrecen estos agentes integrados en motores como Unity, lo que permite agregar un personaje que conversa por voz sin programar cada diálogo.

= Marco referencial

== Manejo de Residuos Peligrosos Biológico-Infecciosos en un consultorio

Un consultorio genera diferentes tipos de residuos, algunos se pueden tirar con la basura común u otros necesitan un manejo especial por el riesgo que representan, los Residuos Peligrosos Biológico-Infecciosos deben separarse desde el momento en que se producen, en él se debe poner especial cuidado en todo lo que ha estado en contacto con sangre o fluidos, y también en los objetos punzocortantes que se usan durante la atención.

Si la separación se hace mal, residuos que necesitan un manejo especial terminan mezclados con la basura común, por eso, una parte clave de la bioseguridad es saber cuáles son los tipos de residuos y los recipientes que les corresponden.

== NOM-087-ECOL-SSA1-2002

Para este proyecto, la *NOM-087-ECOL-SSA1-2002* es una de las referencias principales, esta norma da las reglas para clasificar y manejar los Residuos Peligrosos Biológico-Infecciosos, en el simulador se van a mostrar los recipientes y colores que se usan para separar estos residuos, incluyendo los de punzocortantes y los de residuos comunes, así, el usuario podrá relacionar de forma más directa cada residuo con el lugar donde debe depositarlo.

== Uso de la simulación 3D en la educación

La simulación 3D permite crear espacios virtuales que copian situaciones o lugares reales, una de sus ventajas es que la persona puede interactuar con esos espacios sin correr los riesgos de una situación real.

En este caso, se va a usar la simulación para mostrar un consultorio, el usuario podrá caminar por el consultorio y ver elementos como mesa de operación, el instrumental, el mobiliario y las diferentes estaciones para dejar los residuos, la intención no es solo que memorice qué residuo va en cada recipiente, también se busca que lo vea dentro del espacio donde normalmente trabajaría.

== Especialistas de referencia

Para hacer bien el proyecto, se toma en cuenta el conocimiento de dos especialistas con experiencia en bioseguridad y manejo de Residuos Peligrosos Biológico-Infecciosos:

- *María del Carmen Roa Campos*

- *David Yahutentzi Roa*

Su participación sirve para comprobar que la distribución del consultorio y las situaciones que se muestran en el simulador se parezcan a un entorno odontológico real, además, acompañaron la evaluación del prototipo con estudiantes y revisaron la versión final.

También se usará la *NOM-087-ECOL-SSA1-2002* como base para todo lo que tenga que ver con la clasificación y manejo de los residuos.

= Marco metodológico

== Objetivo general

Crear un simulador interactivo en 3D con `Unity`, este simulador permite a estudiantes y profesionales practicar cómo identificar, clasificar y manejar Residuos Peligrosos Biológico-Infecciosos y residuos comunes dentro de un consultorio virtual.

== Objetivos específicos

- Crear un consultorio virtual en 3D con los elementos más comunes de un consultorio real.

- Incluir distintos recipientes para mostrar la separación de Residuos Peligrosos Biológico-Infecciosos, punzocortantes y residuos comunes.

- Poner letreros que indiquen al usuario qué tipo de residuo va en cada contenedor.

- Permitir que el usuario recorra el consultorio y se acerque a los puntos donde se generan o depositan residuos.

- Agregar mensajes que digan si la clasificación fue correcta o incorrecta y expliquen brevemente la razón.

- Incluir un sistema simple de evaluación con aciertos, errores y puntuación, para que el usuario pueda medir su desempeño.

== Justificación

El manejo adecuado de los residuos es clave para la seguridad en un consultorio, si no se separan bien, aumentan los riesgos para el personal, los pacientes y también para el medio ambiente, por eso nos pareció importante buscar nuevas formas de apoyar la capacitación en este tema. Una de ellas es usar la tecnología para crear un espacio donde se pueda practicar sin usar residuos reales.

El simulador va a mostrar un consultorio muy parecido a uno real, el usuario podrá moverse por el lugar, ver los recipientes y practicar la clasificación, si se equivoca, recibirá una explicación y podrá intentarlo otra vez.

Otra ventaja es que la acción de simulación se puede repetir tantas veces como sea necesario, sin gastar materiales ni generar basura, esto hace que el simulador sirva como complemento de las clases teóricas y como preparación antes de entrar a un consultorio real.

Además, el proyecto quiere mostrar que herramientas como los entornos 3D y la *Realidad Aumentada* pueden usarse en áreas diferentes al entretenimiento, en este caso, sirven como apoyo para enseñar bioseguridad en consultorios.

== Hipótesis

Si se crea un simulador 3D de un consultorio que ayude a identificar y clasificar distintos tipos de residuos según la *NOM-087-ECOL-SSA1-2002*, los usuarios podrán entender y acostumbrarse mejor a la forma correcta de manejar los Residuos Peligrosos Biológico-Infecciosos y los residuos comunes, esto se logra al practicar en un entorno seguro y sin riesgos.

== Alcance

=== Público

El proyecto está pensado sobre todo para estudiantes y personas que trabajan en consultorios o clínicas, también puede usarse como material de apoyo en escuelas del área de la salud para complementar las clases de bioseguridad y manejo de residuos.

=== Tecnología

La construcción se realiza con `Unity`, con recursos de modelado y texturizado 3D para representar el consultorio y sus interacciones. Esta entrega tiene como objetivo el escritorio con teclado y ratón. La realidad aumentada para dispositivos `Android` se plantea como una ampliación; no forma parte de la implementación comprobada aquí.

=== Funcionalidad

Las funciones principales del prototipo serán:

- Caminar libremente por el consultorio.

- Mirar los muebles y los objetos que hay alrededor.

- Identificar los diferentes tipos de residuos.

- Identificar los recipientes que corresponden a cada tipo de residuo.

- Buscar información usando señalizaciones.

- Recibir mensajes cuando la clasificación sea correcta o incorrecta.

- Obtener una puntuación según las decisiones que se tomen.

- Usar avisos en español para que la interacción sea clara.

- Considerar la Realidad Aumentada como ampliación futura del simulador de escritorio.

=== Acciones de simulación

El prototipo se organiza alrededor de cinco acciones, cada una recrea una tarea que se hace en el consultorio y termina con residuos que el usuario debe clasificar:

- *Clasificación por el tipo de desecho:* es la acción central del simulador. El usuario toma un residuo, lo identifica y lo deposita en el recipiente que le corresponde según la *NOM-087-ECOL-SSA1-2002*, el sistema le responde si acertó y por qué.

- *Esterilización de instrumentos de trabajo:* el usuario sigue la ruta del instrumental sucio hasta el área de esterilización, aquí distingue lo que se reutiliza después del proceso de lo que se desecha directamente, como los objetos punzocortantes de un solo uso.

- *Muestra de materiales:* el usuario revisa los materiales y consumibles del consultorio, con esto aprende a reconocer cuáles generan residuos peligrosos y cuáles terminan en la basura común antes de usarlos.

- *Exploración, curación o retiro de piezas dentales:* se representa un procedimiento breve para generar los residuos que le corresponden, por ejemplo, gasas con sangre, piezas dentales extraídas y material de curación. El procedimiento no se simula a detalle clínico, sirve para dar contexto al residuo.

- *Manejo de equipo radiográfico:* la acción de simulación representa una secuencia de radiografía digital: preparar sensor y barrera, representar la toma y retirar barreras. El usuario activa estaciones con mensajes y un tiempo abreviado; el brazo del equipo permanece estático y no se genera radiación. Los residuos del caso son barrera y guantes sin sangre visible, sin químicos de revelado.

Cada acción funciona como un escenario independiente, así, el usuario puede repetir solo la que le interese y el sistema registra sus aciertos y errores por separado.

El proyecto se va a enfocar en clasificar y organizar los residuos dentro del consultorio, los procedimientos odontológicos se representan solo en la medida necesaria para generar los residuos de cada acción, no se busca reproducirlos con detalle clínico ni trabajar con pacientes reales, tampoco se incluye el transporte, tratamiento o disposición final de los residuos después de que salen del consultorio.

Así, la propuesta quiere servir como una herramienta que ayuda al usuario a aprender y practicar antes de enfrentar una situación real, lo hace en un entorno virtual donde cometer errores no implica ningún riesgo para la salud.

= Desarrollo

Esta sección describe cómo se construyó *Consultorio Seguro* a partir de lo planteado en el marco metodológico: primero, la base normativa de los casos que se presentan al usuario; después, la construcción del entorno y de su interacción en `Unity`; luego, los recursos externos utilizados, las pruebas que comprueban el funcionamiento y, por último, los límites del simulador.

== Fundamento del contenido educativo

El ejercicio aplica casos concretos y no equipara todo material usado con un RPBI. La referencia es la NOM-087-SEMARNAT-SSA1-2002, publicada con la denominación ECOL; el catálogo oficial consultado la identifica como vigente @economia2003rpbi.

- Gasas y algodón saturados de sangre: residuos no anatómicos, bolsa roja.

- Agujas y hojas de bisturí usadas: recipiente rígido rojo para punzocortantes.

- Envolturas limpias y barreras con saliva sin sangre: destino común solamente bajo las condiciones descritas por cada caso; se excluyen los supuestos infecciosos especiales y los riesgos químicos.

La separación y el envasado se basan en los apartados 4 y 6.2 y la tabla 2 de la norma @semarnat2003clasificacion.

El instrumental reutilizable sigue una ruta diferente: limpieza, secado, inspección, empaque y esterilización validada de acuerdo con el fabricante. La NOM-013-SSA2-2015 sustenta esta secuencia; llevar un objeto a una estación virtual no representa un ciclo real ni certifica que esté estéril @salud2016bucales.

== Construcción de Consultorio Seguro

=== Diseño y alcance

Consultorio Seguro se desarrolla en Unity como una clínica odontológica interactiva con cinco salas de acciones de simulación. La arquitectura, el equipamiento y las actividades forman una escena editable; los recursos externos cuentan con documentación de procedencia, licencia y adaptaciones.

El diseño visual plantea un interior contemporáneo con proporciones reales, mobiliario utilizable, materiales físicamente basados y luz natural combinada con iluminación clínica. La recepción, la sala de procedimientos y las demás áreas comparten una paleta y criterios de acabado. El estado comprobado de la implementación se registra en la sección de verificación.

La recepción cuenta con un mostrador de planta redondeada, carpintería de archivo, listones de roble a escala y un fondo claro con emblema dental propio. La espera utiliza tapicería cálida, directorio compacto y motivos botánicos originales; el pasillo dispone de protección mural continua. La distribución mantiene libres las rutas de pacientes y personal.

En procedimientos y radiografía, los sillones dentales cuentan con cojines contorneados, costuras, grano fino de vinilo, fuelle y pedal. Las salas disponen de taburetes regulables y, en procedimientos, de una unidad de agua e instrumental con mangueras y escupidera. Estos complementos son geometría propia; las adaptaciones de cada modelo externo se describen en el catálogo y los créditos.

=== Programa arquitectónico

La clínica se sitúa en la planta baja de un edificio alto, con acceso identificable desde la banqueta. El entorno incluye edificios vecinos, calle y mobiliario urbano. Los pisos superiores son contexto exterior; la actividad educativa se desarrolla en la clínica.

La distribución consta de una recepción con mostrador reconocible desde la entrada, espacio de atención al paciente y espacio de trabajo del personal. Una sala de espera con sillones, mesas auxiliares, plantas e información para pacientes deja libre la ruta hacia el pasillo central. Las cinco salas de acciones de simulación se organizan a ambos lados del pasillo, junto con una sala de personal y almacenamiento.

#block(breakable: false)[
  #table(
    columns: (auto, 1fr, 1.6fr),
    inset: 7pt,
    align: left,
    table.header([*Sala*], [*Actividad*], [*Organización funcional*]),
    [01], [Clasificación], [Charola de residuos y destinos de separación accesibles.],
    [02], [Esterilización], [Recepción de instrumental usado, limpieza y preparación para reprocesamiento.],
    [03], [Materiales], [Almacenamiento ordenado y reconocimiento de consumibles.],
    [04], [Procedimientos], [Unidad dental, iluminación operatoria y charola al alcance del usuario.],
    [05], [Radiografía], [Equipo y barreras de protección; clasificación de desechables del caso simulado.],
  )
]

Los nombres y números se colocan a altura de lectura y se orientan para guiar en ambos sentidos. Las instrucciones y el manual de cada acción de simulación deben permanecer visibles desde el espacio de uso, sin atravesar muebles para consultarlos.

=== Materiales, iluminación y modelos

La paleta emplea blancos cálidos, verde salvia, madera clara y tapicería neutra. Los acabados distinguen porcelanato satinado, yeso pintado, madera, acero, cerámica, vidrio y plásticos médicos. Las texturas externas de madera y muro incluyen color, normal y rugosidad; su fuente está en el catálogo. La iluminación y las reflexiones deben evaluarse desde la altura de los ojos, especialmente al cruzar del exterior a la recepción y de esta a las salas.

Los modelos de espera y vegetación proceden de Poly Haven: Modern Arm Chair 01 de Vibrant Nordic y Potted Plant 02 de Rico Cilliers. Las texturas Oak Veneer 01 y Beige Wall 001 proporcionan variación superficial. El equipamiento odontológico y los objetos de la biblioteca se documentan con sus fuentes y adaptaciones individuales.

Una licencia válida no garantiza fidelidad clínica. Parte del equipo de 3D Assets tiene geometría simplificada y el proveedor declara generación mediante inteligencia artificial. El modelo de jeringa es genérico. La biblioteca incluye un maniquí de exhibición para evaluación que no forma parte de la escena. Estas limitaciones se mantienen explícitas; el objetivo de representación arquitectónica no constituye una afirmación de fotorrealismo ya verificado.

=== Interacción y accesibilidad

El recorrido es en primera persona. Los controles usan teclado y ratón, con avisos de interacción en español. El manual está disponible desde el inicio, la pausa y cada sala, con regreso claro al contexto de origen. La puntuación ofrece retroalimentación sobre la decisión, y cada acción de simulación puede repetirse.

La asistencia visual de instrumentos utiliza un contorno blanco discreto y un contorno dorado al apuntar. Se limita a objetos cercanos de la sala actual, desaparece durante la pausa y al sostener o completar el objeto y no codifica el recipiente correcto. Su comportamiento y legibilidad se comprueban en Unity, no por la mera presencia del código.

Los controles definidos son WASD o flechas para caminar, ratón para mirar, Mayús izquierda para aumentar la velocidad y E para interactuar a menos de 2,6 m. R devuelve el objeto sostenido. M abre el manual y Esc gestiona pausa y regreso. Cada acierto suma 10 puntos y cada error resta 5, con un mínimo de cero; el reinicio de la acción de simulación está en el menú de pausa.

La distribución definida en el constructor contiene 13 objetos y 10 pasos previos:

#table(
  columns: (2fr, 1fr, 1fr),
  inset: 6pt,
  table.header([*Acción de simulación*], [*Pasos*], [*Objetos*]),
  [Clasificación], [0], [3],
  [Esterilización], [3], [2],
  [Materiales], [1], [3],
  [Procedimientos], [3], [3],
  [Radiografía digital], [3], [2],
)

Estos recuentos describen la escena; la aprobación de sus recorridos e interacciones se registra por separado.

=== Realismo de la simulación

Para que el consultorio se sienta como un lugar real, la clínica responde a lo que hace el usuario. Varios de estos efectos se agregaron a partir de las observaciones de la evaluación con especialistas y estudiantes. Los efectos se agregan al iniciar Play desde `Scripts/Runtime/Simulacion/`, sin modificar la escena guardada:

- *Física:* cada material tiene un `Rigidbody` con masa, fricción y rebote propios, por ejemplo, la gasa cae blanda y el vaso rebota. Con G se suelta o se lanza el objeto sostenido, que choca con mesas y piso, levanta polvo y suena según el impacto. Soltar un punzocortante cuenta como incidente, resta 5 puntos y el objeto se recoge con pinzas.

- *Manipulación:* es obligatorio tomar guantes del dispensador antes de manipular materiales, una mano enguantada sostiene el objeto, que se puede inspeccionar con la rueda o con clic derecho y arrastre. Los botes de pedal tienen tapa con bisagra y bolsa del color del destino; el contenedor rígido rojo de punzocortantes tiene abertura fija.

- *Movimiento:* el recorrido tiene aceleración, inercia y balanceo de cabeza, y el usuario puede agacharse con C. En Procedimientos el sillón se reclina y sube con el paciente y la lámpara orienta su brazo hacia la boca; en Radiografía el brazo articulado gira hacia la cabeza del paciente.

- *Animaciones:* seis controladores editables en las ventanas Animation y Animator de Unity mueven las tapas, el sillón y su respaldo, la lámpara, el brazo de rayos X, la puerta del autoclave y los paneles de paso, que dan media vuelta y muestran «COMPLETADO». El autoclave completa un ciclo con bandeja, puerta e indicadores.

- *Partículas y sonido:* vapor del autoclave, chorro de agua en los grifos, destellos al acertar, nube roja al rechazar y confeti al completar una acción de simulación. El indicador de exposición se enciende durante la toma de rayos X. Los sonidos se sintetizan por código; no se agregó audio de terceros.

En la recepción se encuentra *Clara*, un personaje no jugable creado en la plataforma `Convai` e integrado con su SDK para Unity, con el que el usuario puede conversar por voz. Es la única parte del simulador que necesita conexión a internet; las acciones de simulación funcionan sin ella.

=== Escena editable y vistas

La escena principal se guarda en `Assets/ConsultorioSeguro/Escenas/ConsultorioSeguro.unity`. La jerarquía organiza arquitectura, techos y torre, equipamiento, entorno urbano, iluminación, interacción y vistas. Los objetos se inspeccionan y editan antes de iniciar Play.

El menú *Consultorio Seguro → Vistas* ofrece exterior, recepción, espera, pasillo, las cinco salas, personal y corte superior. El corte oculta techos y torre únicamente para la inspección del editor. La herramienta de captura utiliza cámaras de Unity a 1,65 m para los interiores; la cámara exterior también se sitúa a 1,65 m y dirige la mirada hacia la torre; únicamente el corte utiliza una posición elevada. Los menús y el comportamiento durante el recorrido requieren una comprobación separada en ejecución.


== Recursos externos y dependencias

=== Registro exhaustivo de recursos externos

El siguiente catálogo registra 51 recursos originales en 18 carpetas, de `Assets/Terceros`, incluidos archivos de evaluación que pueden no aparecer en la escena. Las dependencias de software y los recursos esenciales de TextMesh Pro se describen a continuación y no forman parte de ese recuento. Cada entrada incluye fuente, autor, licencia, archivos y modificaciones. Se conservan los nombres originales para identificar las páginas de descarga. La fecha de consulta corresponde al registro de procedencia de cada recurso.

La biblioteca registra originales y derivados, mientras que los créditos de la aplicación y `CREDITOS.md` reproducen estas atribuciones. Los recursos CC0 permiten adaptación; los tres recursos CC BY 3.0 mantienen autor, fuente, licencia y declaración de cambios. Noto Sans Regular se conserva bajo SIL Open Font License 1.1 con su aviso de derechos y licencia íntegra. Los metadatos de 3D Assets especifican diferentes modelos de IA: no se atribuye un único modelo generador a toda la biblioteca.

#block[
  #include "media/catalogo-recursos.typ"
]

=== Dependencias y recursos esenciales de Unity

El proyecto declara Unity 6000.4.6f1, Universal Render Pipeline 17.4.0, Input System 1.19.0, uGUI 2.0.0, Unity glTFast 6.20.0 y Unity Test Framework 1.6.0. Los paquetes se conservan sin modificaciones; sus versiones están en `Packages/manifest.json` y sus dependencias transitivas en `Packages/packages-lock.json`.

*TextMesh Pro / uGUI 2.0.0.* Autor y distribuidor: Unity Technologies ApS. Fuente: #link("https://docs.unity3d.com/Packages/com.unity.ugui@2.0/manual/index.html")[documentación oficial de uGUI]. Licencia: #link("https://unity.com/legal/licenses/unity-companion-license")[Unity Companion License]. Se importaron 33 recursos esenciales de shaders, ajustes, estilos y fuentes de respaldo del archivo `TMP Essential Resources.unitypackage` del paquete instalado. Los 33 coinciden con el original mediante SHA-256; no se modificaron. El aviso de licencia se conserva en `Assets/TextMesh Pro/LICENSE-Unity.md`.

*Liberation Sans.* Recurso de respaldo incluido en el paquete de Unity. Avisos de autoría: datos digitalizados © 2010 Google Corporation; © 2012 Red Hat, Inc. Fuente: #link("https://github.com/liberationfonts/liberation-fonts")[Liberation Fonts]. Licencia: #link("https://github.com/liberationfonts/liberation-fonts/blob/main/LICENSE")[SIL Open Font License 1.1]. La fuente TTF, sus atlas SDF y materiales se importaron sin cambios; la licencia íntegra acompaña al archivo. Los rótulos de la clínica usan Noto Sans y los menús usan la fuente integrada `LegacyRuntime.ttf` de Unity.

*Unity glTFast 6.20.0.* Autor: Unity Technologies y autores de Unity glTFast. Fuente: #link("https://docs.unity3d.com/Packages/com.unity.cloud.gltfast@6.20/manual/index.html")[documentación oficial]. Licencia: #link("https://www.apache.org/licenses/LICENSE-2.0")[Apache License 2.0]. Paquete de importación conservado sin cambios.

`Documentacion/DEPENDENCIAS.md` y `procedencia-dependencias.json` del proyecto enumeran la procedencia de los recursos distribuidos con Unity, sus archivos y comprobaciones. El catálogo de recursos externos contiene la atribución individual de Noto Sans y de los modelos y texturas.

#pagebreak()

== Verificación y evidencias

=== Recorrido y acciones de simulación

*Verificación al 5 de octubre de 2026:* Unity 6000.4.6f1 abre y compila la escena; las siete pruebas de PlayMode terminan aprobadas, sin fallos. La escena contiene 10 pasos y 13 objetos entre las cinco acciones de simulación. El informe XML acompaña al proyecto; la ejecución documentada termina a las 22:08:56 de Ciudad de México (6 de octubre, 04:08:56 UTC).

La prueba de integración desplaza el CharacterController real desde la banqueta hasta recepción, recorre el frente y la parte posterior del registro, la espera, el pasillo, las cinco salas y el área de personal, y vuelve a salir. La interacción se comprueba mediante rayos desde la cámara a altura de ojos y los colliders de la escena. Se verifican manuales, pasos, recogida, consulta de recipientes, depósito, puntuación y regreso a los menús. Pruebas adicionales cubren errores, restitución de objetos, orden, reinicio, atajo M y restricciones del contorno.

Se inspeccionaron 18 imágenes capturadas en Unity: 12 vistas arquitectónicas y seis de ejecución. Las capturas de ejecución utilizan temporalmente el Canvas en modo ScreenSpaceCamera para que Camera.Render incluya la interfaz real. Los archivos de origen y sus sumas SHA-256 permiten identificar cada imagen.

El proyecto se abrió desde Unity Hub y se inspeccionaron recepción, procedimientos y radiografía mediante las vistas del editor, con la escena guardada y visible sin entrar en Play. Mediante clics y teclado en la interfaz del editor se verificaron inicio, manual, desplazamiento de lectura, créditos, Volver, pausa, Reanudar y atajo M. No se completó una caminata manual con teclado y ratón por todas las salas; el recorrido íntegro documentado es automático. Tampoco se evaluaron rendimiento en otros equipos, accesibilidad con dispositivos alternativos ni todos los ángulos de oclusión del contorno.

La iluminación combina luz directa, rellenos y ocho sondas de reflexión guardadas; no se horneó iluminación global. El renderizado Forward+ usa sombras suaves y mezcla de sondas con proyección de caja. Los vidrios transparentes no proyectan sombras opacas. Parte del equipo dental presenta geometría simplificada. Las imágenes muestran el nivel visual obtenido, sin afirmar que se haya alcanzado fotorrealismo.

=== Efectos y modelos de simulación

*Verificación al 23 de noviembre de 2026:* después de incorporar los efectos de simulación, una nueva ejecución en Unity 6000.4.6f1 reúne *31 pruebas de PlayMode aprobadas, sin fallos*. Incluye las 7 pruebas anteriores del recorrido y las acciones de simulación, 14 pruebas de efectos (física, movimiento, partículas, manipulación y animaciones) y 10 pruebas sobre la escena entregable: pacientes en los sillones, respaldo que se reclina, brazo de rayos X que gira sin mover su base, ciclo completo del autoclave, 17 recipientes con tapa, pedal y bolsa, guantes obligatorios, incidente con punzocortante recogido con pinzas, indicador de exposición y propiedades físicas por material. El recorrido íntegro se pone guantes en cada sala.

No se realizó una prueba manual con teclado y ratón de la inspección con clic derecho ni del lanzamiento con G. El personaje de Convai se incorporó después de esta ejecución y no está cubierto por las pruebas automatizadas.

=== Capturas y registros

Los registros `Capturas/REVISION.md`, `ENTREGA.md`, `Verificacion/pruebas-playmode.xml` y `Verificacion/pruebas-modelos-simulacion-2026-11-23.xml` detallan la evidencia. Las cuatro capturas siguientes son copias íntegras; `media/origen-capturas-unity.json` conserva sus sumas. Se renderizaron de nuevo el 14 de diciembre de 2026, con las mismas cámaras de las vistas del editor, por lo que ya muestran los botes de pedal, los pacientes en los sillones, a Clara en la recepción y los carteles de los ODS. El mapa de la clínica que las acompaña usa la cámara del corte superior al doble de resolución (`media/mapa-clinica.jpg`); sus marcadores se dibujan en el documento.

#include "media/evidencias-unity.typ"

== Evaluación con especialistas y estudiantes

=== Participantes y procedimiento

El 21 de noviembre de 2026, el prototipo se evaluó con los especialistas de referencia, *María del Carmen Roa Campos* y *David Yahutentzi Roa*, y con un grupo de *seis estudiantes*. Primero, los especialistas explicaron a los estudiantes cómo se manejan los residuos en cada caso; después, los estudiantes usaron el simulador y realizaron las distintas acciones de simulación con teclado y ratón. Al terminar, los participantes compartieron sus observaciones.

=== Observaciones y cambios realizados

Las observaciones se resumen en cinco puntos, que se atendieron en varias sesiones de trabajo a partir del 23 de noviembre de 2026:

#block[
  #set par(justify: false, leading: .65em)
  #table(
    columns: (1fr, 1.6fr),
    inset: 7pt,
    align: left,
    table.header([*Observación*], [*Cambio realizado*]),
    [Faltaban animaciones.],
    [Seis controladores de animación: autoclave con bandeja y puerta, sillón que se reclina con el paciente, lámpara, brazo de rayos X, tapas de los botes de pedal y paneles de paso que muestran «COMPLETADO».],

    [Varios objetos parecían colocados al azar.],
    [Se reacomodaron el instrumental, los materiales y los recipientes según su uso en cada sala, y se cambiaron las cajas por botes de pedal y contenedores de punzocortantes reales.],

    [Nadie recibía al usuario al entrar, por lo que no se sabía qué hacer hasta llegar a la primera sala.],
    [Clara, un personaje creado con `Convai`, recibe al usuario en la recepción, lo saluda y responde sus preguntas por voz.],

    [No había sonidos de retroalimentación.],
    [Tonos distintos para acierto y error, y sonidos de impactos, tapas, grifos, autoclave y toma de rayos X, sintetizados por código.],

    [No había suficientes partículas para mostrar si algo ocurrió o no.],
    [Destello al acertar, nube roja al rechazar, confeti al completar la sala, polvo al caer un objeto, vapor del autoclave y agua en los grifos.],
  )
]

=== Revisión final

La versión final se presentó a los especialistas, quienes no propusieron más cambios. Señalaron que el simulador es útil en las *primeras etapas del aprendizaje*, porque mantiene los riesgos completamente fuera del alcance de quien aprende y le da *confianza* antes de enfrentarse a un consultorio real.

Esta evaluación es cualitativa: recoge la opinión de los participantes, pero no mide con un instrumento cuánto mejoró su conocimiento.

== Límites del simulador

La aplicación representa decisiones de separación y manejo inicial; no reproduce una extracción, una esterilización validada o un estudio radiográfico real. Quedan fuera de alcance la certificación de instalaciones, dosimetría, transporte y disposición final. De acuerdo con los especialistas, el simulador es un apoyo para las primeras etapas del aprendizaje y no sustituye la práctica supervisada en un consultorio real.

El simulador está orientado al escritorio. La exportación a Android y la realidad aumentada requieren su propia implementación y verificación; no se declaran completas. La conversación con Clara depende de un servicio externo y de la conexión a internet, por lo que su disponibilidad no está garantizada.

#pagebreak()

= Conclusiones

El desarrollo de *Consultorio Seguro* cumplió el objetivo general de crear un simulador interactivo en 3D con `Unity` para practicar la identificación, clasificación y manejo de Residuos Peligrosos Biológico-Infecciosos y residuos comunes dentro de un consultorio virtual. El resultado es una clínica odontológica que se puede recorrer en primera persona, con recepción, sala de espera, pasillo, sala de personal y cinco salas donde se realizan las acciones de simulación.

Los objetivos específicos se atendieron de la siguiente manera:

- *Consultorio virtual:* la escena reproduce una clínica con proporciones reales, mobiliario, equipo dental y materiales físicamente basados, y se conserva editable para seguir mejorándola.

- *Recipientes de separación:* el usuario encuentra bolsas roja y amarilla, contenedores rígidos para punzocortantes, botes para residuos comunes y una ruta de reprocesamiento para el instrumental reutilizable.

- *Señalización:* cada sala tiene su nombre, número, pasos y manual visibles desde el espacio de uso.

- *Recorrido:* el usuario puede caminar por toda la clínica y acercarse a los puntos donde se generan y depositan los residuos.

- *Mensajes de retroalimentación:* cada decisión recibe una respuesta que indica si fue correcta y explica la regla que se aplica.

- *Evaluación:* la puntuación suma 10 puntos por acierto y resta 5 por error, con registro separado por sala y la posibilidad de reiniciar cada acción de simulación.

Estos resultados se comprobaron con pruebas automatizadas: la última ejecución reúne 31 pruebas de PlayMode aprobadas que recorren la clínica completa, resuelven las cinco acciones de simulación y verifican los efectos de física, manipulación y animación. Las pruebas confirman que el simulador *funciona* como se diseñó, pero no miden cuánto *aprenden* los usuarios.

Para eso fue importante la evaluación con los especialistas, María del Carmen Roa Campos y David Yahutentzi Roa, y con seis estudiantes. Sus observaciones mostraron que un simulador correcto en su contenido todavía puede ser difícil de usar: sin animaciones, sonidos ni partículas, el usuario no tenía claro si sus acciones habían tenido efecto, y sin alguien que lo recibiera no sabía por dónde empezar. Atender estas observaciones confirmó lo que plantea el marco teórico sobre la retroalimentación @hattie2007power: no basta con un mensaje en pantalla, la respuesta del entorno también debe verse y escucharse.

En cuanto a la hipótesis, la evaluación la respalda de forma cualitativa. Los especialistas no propusieron más cambios a la versión final y consideraron que el simulador es útil en las primeras etapas del aprendizaje, porque mantiene los riesgos fuera del alcance de quien aprende y le da confianza, lo que coincide con lo que el marco teórico atribuye a un entorno seguro con práctica repetible y retroalimentación inmediata @issenberg2005features. Sin embargo, para comprobarla por completo haría falta medir el aprendizaje, por ejemplo, comparando los resultados de los estudiantes antes y después de usar el simulador con un grupo más amplio.

Durante el desarrollo también se confirmó que la representación visual y la exactitud del contenido son cosas distintas. Un modelo con licencia válida o una escena con buena iluminación no garantizan fidelidad clínica, por eso el documento registra la procedencia de cada recurso, distingue lo que se comprobó de lo que no y limita los casos a situaciones concretas sustentadas en la *NOM-087-ECOL-SSA1-2002* y la *NOM-013-SSA2-2015*.

Como trabajo futuro se proponen los siguientes pasos:

- Medir el aprendizaje con un instrumento de evaluación antes y después de usar el simulador, con un grupo de estudiantes más amplio.

- Realizar una caminata manual completa con teclado y ratón por todas las salas y probar a Clara con distintas condiciones de conexión.

- Medir el rendimiento en otros equipos y revisar la accesibilidad con distintos dispositivos.

- Desarrollar la versión para `Android` con realidad aumentada, que en esta entrega se plantea solo como ampliación.

Finalmente, el proyecto muestra que los entornos virtuales 3D pueden usarse fuera del entretenimiento como apoyo para la enseñanza de la bioseguridad. Practicar la separación de residuos sin usar materiales reales no genera basura ni riesgos, y ayuda a formar un hábito que protege al personal de salud, a los pacientes, a quienes recolectan los residuos y al ambiente.

#pagebreak()

#bibliography("media/referencias.bib", style: "apa")
