import {arduinoSessionFromReport, hasCurrentArduinoLights, hasCurrentSimulation, integrationState, isArduinoSession} from './arduino-state.js';

const $ = id => document.getElementById(id);
const key = 'cysa.arduino-integration';
let session = null;
try {
    const saved = JSON.parse(sessionStorage.getItem(key) || 'null');
    if (isArduinoSession(saved?.port, saved?.id) && Date.now() - saved.created <= 4 * 3600000) session = saved;
} catch { /* El seguimiento en memoria funciona aunque el navegador bloquee el almacenamiento. */ }
const params = new URLSearchParams(location.search);
const port = params.get('arduino'), id = params.get('sesion');
if (isArduinoSession(port, id) && (session?.port !== port || session?.id !== id))
    saveSession({port, id, created: Date.now()});

function saveSession(value) {
    session = value;
    try { sessionStorage.setItem(key, JSON.stringify(session)); } catch { /* Seguir en memoria. */ }
}

function observeArduino(board) {
    const detected = arduinoSessionFromReport(board);
    if (!detected || (session?.id === detected.id && session?.port === detected.port)) return;
    saveSession(detected);
}
let lastProof;
let simulated = false;
let simulatedTarget;
export const arduinoGuided = () => Boolean(simulated ? simulatedTarget : session);
export const arduinoTargetId = () => simulated ? simulatedTarget?.id : session?.target?.id;

function renderVisualConfirmation() {
    const complete = !simulated && session?.visual === true && lastProof === 'applied';
    $('arduinoTitle').textContent = complete ? 'Prueba completada correctamente' : simulated ? 'Luces del banco simulado' : 'Luces del Arduino';
    $('arduinoConfirmation').hidden = simulated || !session || complete;
    $('arduinoVisual').hidden = simulated || !session;
    $('arduinoFinished').hidden = !complete;
    if (complete) {
        $('arduinoVisual').textContent = 'Conexión, autorización MFA, aplicación del plan y LEDs verificados. No quedan pasos pendientes en esta prueba.';
        if (lastProof === 'applied') $('arduinoProgress').textContent = 'Prueba finalizada. El plan autorizado sigue activo en el Arduino.';
    } else if (session?.visual === false) {
        $('arduinoVisual').textContent = 'Los LEDs no coinciden. La demostración queda pendiente: revisa pines, cableado y orientación NS / EO.';
    } else {
        $('arduinoVisual').textContent = 'La confirmación visual se habilita al coincidir el recibo y el plan activo.';
    }
}

export function initArduinoGuide() {
    $('arduinoReturn').onclick = () => { location.hash = 'conteos'; };
    for (const [id, answer] of [['arduinoMatch', true], ['arduinoMismatch', false]]) {
        $(id).onclick = () => {
            if (!session || lastProof !== 'applied') return;
            saveSession({...session, visual: answer});
            renderVisualConfirmation();
        };
    }
    renderArduinoGuide([], null);
}

export function followArduinoPlan(plan) {
    const target = {id: plan.id, plan: plan.documento.plan_id};
    simulatedTarget = target;
    if (session && !simulated) saveSession({...session, target, visual: undefined});
    lastProof = 'waiting';
    renderVisualConfirmation();
    $('arduinoIntegration').scrollIntoView({behavior: 'smooth', block: 'start'});
}

export function renderArduinoGuide(plans, board) {
    observeArduino(board);
    simulated = hasCurrentSimulation(board);
    const target = simulated ? simulatedTarget : session?.target;
    const simulatedPlan = simulated && plans.find(row => row.id === target?.id);
    let proof = integrationState(session, target, plans, board);
    if (simulated) {
        if (board.fase_actual === 'INTERMITENTE') {
            proof = {kind:'error', text:'El banco simulado reportó una falla.'};
        } else if (board.estado_controlador !== 'conectado') {
            proof = {kind:'offline', text:'Banco simulado en modo local. Esperando comunicación con el centro.'};
        } else if (['rechazado', 'caducado'].includes(simulatedPlan?.estado_envio)) {
            proof = {kind:'error', text:'El banco simulado no aplicó el plan. ' + (simulatedPlan.detalle_envio || simulatedPlan.estado_envio)};
        } else if (simulatedPlan?.estado_envio === 'aplicado' && board.plan_activo === target.plan) {
            proof = {kind:'simulated', text:'Plan aplicado en el banco simulado. Las luces siguen la fase del controlador.'};
        } else if (target) {
            proof = {kind:'waiting', text:'Esperando que el banco simulado reporte el plan autorizado como activo.'};
        } else {
            proof = {kind:'simulated', text:'Banco simulado en vivo. Autoriza una propuesta para seguir sus fases.'};
        }
    }
    lastProof = proof.kind;
    $('arduinoProgress').textContent = proof.text;
    $('arduinoProgress').classList.toggle('error', ['offline','error'].includes(proof.kind));
    $('arduinoPort').textContent = simulated ? 'MMU simulada' : session?.port || 'Sin conexión';
    $('arduinoTarget').textContent = target?.plan || 'Todavía no seleccionado';
    $('arduinoLightHelp').textContent = simulated
        ? 'Vista en vivo de las órdenes del controlador en software.'
        : 'Las luces son las órdenes del controlador. Compáralas con los LED del banco.';
    const current = simulated || hasCurrentArduinoLights(session, board);
    $('arduinoActive').textContent = current ? board.plan_activo : 'Sin confirmar';
    $('arduinoPhase').textContent = current ? board.fase_actual : 'Sin confirmar';
    $('arduinoTimestamp').textContent = board?.timestamp ? new Date(board.timestamp).toLocaleTimeString('es') : 'Sin reporte';
    for (const group of ['NS','EO']) {
        const color = current ? board.luces?.[group] : null;
        const container = $('arduinoLights' + group);
        for (const light of container.querySelectorAll('[data-light]'))
            light.classList.toggle('lit', light.dataset.light === color);
        $('arduinoColor' + group).textContent = ({G:'VERDE',Y:'ÁMBAR',R:'ROJO'})[color] || 'Sin confirmar';
    }
    $('arduinoMatch').disabled = $('arduinoMismatch').disabled = proof.kind !== 'applied';
    renderVisualConfirmation();
}
