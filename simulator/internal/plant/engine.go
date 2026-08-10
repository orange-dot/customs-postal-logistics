package plant

import (
	"cmp"
	"container/heap"
	"errors"
	"fmt"
	"maps"
	"slices"
	"sync"

	"customs-postal-logistics/simulator/internal/spec"
)

var (
	ErrDisconnected   = errors.New("field connection is unavailable")
	ErrIllegalAddress = errors.New("illegal field address")
	ErrIllegalValue   = errors.New("illegal field value")
	ErrWriteRejected  = errors.New("write rejected by synthetic plant")
	ErrCollisionRisk  = errors.New("synthetic item would collide")
)

type Event struct {
	TimeMS        int64
	Component     string
	Kind          string
	CorrelationID string
	Payload       map[string]any
}

type Sink func(Event)

type Engine struct {
	mu sync.Mutex

	profile spec.Profile
	sink    Sink
	nowMS   int64
	order   int64
	queue   eventQueue

	items       map[string]*itemState
	sensors     map[string]bool
	stuckSensor map[string]bool

	motorRequested    bool
	motorActual       bool
	diverterRequested bool
	diverterActual    bool
	emergencyStop     bool
	jam               bool
	connected         bool
	connectionEpoch   uint16
	restartCount      uint16
	watchdogValue     uint16
	watchdogDeadline  int64
	quality           string

	rejectedWrites map[string]bool
	delayed        map[string]int64
	generation     map[string]uint64
	staleRead      bool
	staleDiscrete  []bool
	staleInputs    []uint16
}

type itemState struct {
	ID                  string
	LengthMM            float64
	PositionMM          float64
	VelocityMMPerSecond float64
	ExpectedExit        string
}

type State struct {
	NowMS             int64               `json:"nowMs"`
	Items             map[string]float64  `json:"items"`
	ZoneOccupancy     map[string][]string `json:"zoneOccupancy"`
	MotorRequested    bool                `json:"motorRequested"`
	MotorActual       bool                `json:"motorActual"`
	DiverterRequested bool                `json:"diverterRequested"`
	DiverterActual    bool                `json:"diverterActual"`
	EmergencyStop     bool                `json:"emergencyStop"`
	Jam               bool                `json:"jam"`
	Connected         bool                `json:"connected"`
	Quality           string              `json:"quality"`
	ConnectionEpoch   uint16              `json:"connectionEpoch"`
	RestartCount      uint16              `json:"restartCount"`
}

func New(profile spec.Profile, sink Sink) *Engine {
	engine := &Engine{
		profile:          profile,
		sink:             sink,
		items:            make(map[string]*itemState),
		sensors:          make(map[string]bool),
		stuckSensor:      make(map[string]bool),
		connected:        true,
		connectionEpoch:  1,
		watchdogDeadline: -1,
		quality:          "fresh",
		rejectedWrites:   make(map[string]bool),
		delayed:          make(map[string]int64),
		generation:       make(map[string]uint64),
	}
	for _, sensor := range profile.Topology.Sensors {
		engine.sensors[sensor.ID] = false
	}
	heap.Init(&engine.queue)
	return engine
}

func (engine *Engine) NowMS() int64 {
	engine.mu.Lock()
	defer engine.mu.Unlock()
	return engine.nowMS
}

func (engine *Engine) Connected() bool {
	engine.mu.Lock()
	defer engine.mu.Unlock()
	return engine.connected
}

func (engine *Engine) Snapshot() State {
	engine.mu.Lock()
	defer engine.mu.Unlock()

	positions := make(map[string]float64, len(engine.items))
	for id, item := range engine.items {
		positions[id] = item.PositionMM
	}
	return State{
		NowMS:             engine.nowMS,
		Items:             positions,
		ZoneOccupancy:     engine.zoneOccupancy(),
		MotorRequested:    engine.motorRequested,
		MotorActual:       engine.motorActual,
		DiverterRequested: engine.diverterRequested,
		DiverterActual:    engine.diverterActual,
		EmergencyStop:     engine.emergencyStop,
		Jam:               engine.jam,
		Connected:         engine.connected,
		Quality:           engine.quality,
		ConnectionEpoch:   engine.connectionEpoch,
		RestartCount:      engine.restartCount,
	}
}

func (engine *Engine) InjectItem(input spec.Item, correlationID string) error {
	engine.mu.Lock()
	defer engine.mu.Unlock()

	if err := (spec.Action{Kind: "inject_item", Item: &input}).Validate(); err != nil {
		return fmt.Errorf("%v: %w", err, ErrIllegalValue)
	}
	if _, exists := engine.items[input.ID]; exists {
		return fmt.Errorf("item %q already exists: %w", input.ID, ErrIllegalValue)
	}
	if len(engine.items) >= 16 {
		return fmt.Errorf("plant item limit reached: %w", ErrIllegalValue)
	}
	for _, existing := range engine.items {
		if intervalsTouchOrOverlap(0, input.LengthMM, existing.PositionMM, existing.LengthMM) {
			engine.record("collision_risk", correlationID, map[string]any{
				"incomingItemId": input.ID, "existingItemId": existing.ID,
				"location": "induction",
			})
			return ErrCollisionRisk
		}
	}
	engine.items[input.ID] = &itemState{
		ID:                  input.ID,
		LengthMM:            input.LengthMM,
		VelocityMMPerSecond: input.VelocityMMPerSecond,
		ExpectedExit:        input.ExpectedExit,
	}
	engine.record("item_injected", correlationID, map[string]any{
		"itemId": input.ID, "lengthMm": input.LengthMM,
		"velocityMmPerSecond": input.VelocityMMPerSecond, "expectedExit": input.ExpectedExit,
	})
	engine.updateSensors(correlationID)
	return nil
}

func (engine *Engine) Advance(durationMS int64, correlationID string) error {
	engine.mu.Lock()
	defer engine.mu.Unlock()

	if durationMS < 0 {
		return ErrIllegalValue
	}
	target := engine.nowMS + durationMS
	for engine.nowMS < target {
		step := min(engine.profile.TickMS, target-engine.nowMS)
		engine.nowMS += step
		if engine.watchdogDeadline >= 0 && engine.nowMS >= engine.watchdogDeadline && (engine.motorActual || engine.motorRequested) {
			engine.record("watchdog_expired", correlationID, map[string]any{"deadlineMs": engine.watchdogDeadline})
			engine.forceSafeStop("watchdog", correlationID)
		}
		engine.applyDueEvents()
		engine.moveItems(step, correlationID)
	}
	engine.record("time_advanced", correlationID, map[string]any{"durationMs": durationMS})
	return nil
}

func (engine *Engine) SetEmergencyStop(active bool, correlationID string) {
	engine.mu.Lock()
	defer engine.mu.Unlock()

	if engine.emergencyStop == active {
		return
	}
	engine.emergencyStop = active
	engine.record("emergency_stop_changed", correlationID, map[string]any{"active": active})
	if active {
		engine.forceSafeStop("emergency_stop", correlationID)
	}
}

func (engine *Engine) SetConnection(connected bool, correlationID string) {
	engine.mu.Lock()
	defer engine.mu.Unlock()

	if engine.connected == connected {
		return
	}
	engine.connected = connected
	if connected {
		engine.connectionEpoch++
	} else {
		engine.quality = "unknown"
	}
	engine.record("connection_state_changed", correlationID, map[string]any{
		"connected": connected, "connectionEpoch": engine.connectionEpoch,
	})
}

func (engine *Engine) Restart(correlationID string) {
	engine.mu.Lock()
	defer engine.mu.Unlock()

	positions := make(map[string]float64, len(engine.items))
	for id, item := range engine.items {
		positions[id] = item.PositionMM
	}
	engine.motorRequested = false
	engine.motorActual = false
	engine.diverterRequested = false
	engine.diverterActual = false
	engine.watchdogDeadline = -1
	engine.watchdogValue = 0
	engine.queue = nil
	heap.Init(&engine.queue)
	engine.restartCount++
	engine.quality = "unknown"
	engine.updateSensors(correlationID)
	engine.record("plant_restarted", correlationID, map[string]any{
		"itemsPreserved": true, "itemPositionsMm": positions, "restartCount": engine.restartCount,
	})
}

func (engine *Engine) InjectFault(fault spec.Fault, correlationID string) error {
	engine.mu.Lock()
	defer engine.mu.Unlock()

	if err := fault.Validate(); err != nil {
		return fmt.Errorf("%v: %w", err, ErrIllegalValue)
	}
	active := *fault.Active
	switch fault.Kind {
	case "jam":
		engine.jam = active
		if active {
			engine.forceSafeStop("jam", correlationID)
		}
	case "stuck_sensor":
		if active {
			engine.stuckSensor[fault.Target] = *fault.BoolValue
		} else {
			delete(engine.stuckSensor, fault.Target)
		}
		engine.updateSensors(correlationID)
	case "delayed_actuation":
		if active {
			engine.delayed[fault.Target] = fault.DelayMS
		} else {
			delete(engine.delayed, fault.Target)
		}
	case "rejected_write":
		engine.rejectedWrites[fault.Target] = active
	case "stale_read":
		engine.staleRead = active
		if active {
			engine.staleDiscrete = engine.currentDiscrete()
			engine.staleInputs = engine.currentInputs()
			engine.quality = "stale"
		} else if engine.quality == "stale" {
			engine.quality = "unknown"
		}
	default:
		return ErrIllegalValue
	}
	engine.record("fault_changed", correlationID, map[string]any{
		"kind": fault.Kind, "target": fault.Target, "active": active,
		"delayMs": fault.DelayMS, "boolValue": fault.BoolValue,
	})
	return nil
}

func (engine *Engine) ReadCoils(address, quantity uint16, correlationID string) ([]bool, error) {
	engine.mu.Lock()
	defer engine.mu.Unlock()
	if !engine.connected {
		return nil, ErrDisconnected
	}
	values := []bool{engine.motorRequested, engine.diverterRequested}
	return engine.sliceBits("coil", values, address, quantity, correlationID, "fresh")
}

func (engine *Engine) ReadDiscreteInputs(address, quantity uint16, correlationID string) ([]bool, error) {
	engine.mu.Lock()
	defer engine.mu.Unlock()
	if !engine.connected {
		return nil, ErrDisconnected
	}
	quality := engine.quality
	values := engine.currentDiscrete()
	if engine.staleRead {
		quality = "stale"
		values = slices.Clone(engine.staleDiscrete)
		engine.record("stale_read_returned", correlationID, map[string]any{"table": "discrete_input"})
	}
	result, err := engine.sliceBits("discrete_input", values, address, quantity, correlationID, quality)
	if err == nil && !engine.staleRead && engine.quality == "unknown" {
		engine.quality = "fresh"
	}
	return result, err
}

func (engine *Engine) ReadHoldingRegisters(address, quantity uint16, correlationID string) ([]uint16, error) {
	engine.mu.Lock()
	defer engine.mu.Unlock()
	if !engine.connected {
		return nil, ErrDisconnected
	}
	return engine.sliceRegisters("holding_register", []uint16{engine.watchdogValue}, address, quantity, correlationID, "fresh")
}

func (engine *Engine) ReadInputRegisters(address, quantity uint16, correlationID string) ([]uint16, error) {
	engine.mu.Lock()
	defer engine.mu.Unlock()
	if !engine.connected {
		return nil, ErrDisconnected
	}
	quality := engine.quality
	values := engine.currentInputs()
	if engine.staleRead {
		quality = "stale"
		values = slices.Clone(engine.staleInputs)
		if len(values) > 0 {
			values[0] = qualityCode("stale")
		}
		engine.record("stale_read_returned", correlationID, map[string]any{"table": "input_register"})
	}
	result, err := engine.sliceRegisters("input_register", values, address, quantity, correlationID, quality)
	if err == nil && !engine.staleRead && engine.quality == "unknown" {
		engine.quality = "fresh"
	}
	return result, err
}

func (engine *Engine) WriteCoil(address uint16, value bool, correlationID string) error {
	engine.mu.Lock()
	defer engine.mu.Unlock()
	if !engine.connected {
		return ErrDisconnected
	}
	var signal string
	switch address {
	case 0:
		signal = "motor_run_request"
	case 1:
		signal = "diverter_exception_request"
	default:
		return ErrIllegalAddress
	}
	engine.record("command_requested", correlationID, map[string]any{"signal": signal, "boolValue": value})
	if engine.rejectedWrites[signal] {
		engine.record("write_rejected", correlationID, map[string]any{"signal": signal})
		engine.record("protocol_result", correlationID, map[string]any{"signal": signal, "outcome": "rejected"})
		return ErrWriteRejected
	}

	if signal == "motor_run_request" {
		engine.motorRequested = value
		if value {
			engine.watchdogDeadline = engine.nowMS + engine.profile.WatchdogMS
		} else {
			engine.watchdogDeadline = -1
		}
	} else {
		engine.diverterRequested = value
	}
	engine.generation[signal]++
	delay := int64(0)
	if signal == "diverter_exception_request" {
		delay = 50
	}
	if configured, ok := engine.delayed[signal]; ok {
		delay = configured
		engine.record("delayed_actuation_scheduled", correlationID, map[string]any{"signal": signal, "delayMs": delay})
	}
	engine.schedule(signal, value, delay, engine.generation[signal], correlationID)
	engine.applyDueEvents()
	engine.record("protocol_result", correlationID, map[string]any{"signal": signal, "outcome": "accepted"})
	return nil
}

func (engine *Engine) WriteHoldingRegister(address, value uint16, correlationID string) error {
	engine.mu.Lock()
	defer engine.mu.Unlock()
	if !engine.connected {
		return ErrDisconnected
	}
	if address != 0 {
		return ErrIllegalAddress
	}
	const signal = "watchdog_heartbeat"
	engine.record("command_requested", correlationID, map[string]any{"signal": signal, "uintValue": value})
	if engine.rejectedWrites[signal] {
		engine.record("write_rejected", correlationID, map[string]any{"signal": signal})
		engine.record("protocol_result", correlationID, map[string]any{"signal": signal, "outcome": "rejected"})
		return ErrWriteRejected
	}
	engine.watchdogValue = value
	if engine.motorRequested || engine.motorActual {
		engine.watchdogDeadline = engine.nowMS + engine.profile.WatchdogMS
	}
	engine.record("protocol_result", correlationID, map[string]any{"signal": signal, "outcome": "accepted"})
	return nil
}

func (engine *Engine) sliceBits(table string, values []bool, address, quantity uint16, correlationID, quality string) ([]bool, error) {
	if quantity == 0 || int(address)+int(quantity) > len(values) {
		return nil, ErrIllegalAddress
	}
	result := slices.Clone(values[int(address) : int(address)+int(quantity)])
	engine.record("field_observed", correlationID, map[string]any{
		"table": table, "address": address, "quantity": quantity, "quality": quality, "values": result,
	})
	return result, nil
}

func (engine *Engine) sliceRegisters(table string, values []uint16, address, quantity uint16, correlationID, quality string) ([]uint16, error) {
	if quantity == 0 || int(address)+int(quantity) > len(values) {
		return nil, ErrIllegalAddress
	}
	result := slices.Clone(values[int(address) : int(address)+int(quantity)])
	engine.record("field_observed", correlationID, map[string]any{
		"table": table, "address": address, "quantity": quantity, "quality": quality, "values": result,
	})
	return result, nil
}

func (engine *Engine) currentDiscrete() []bool {
	return []bool{
		engine.sensors["entry"], engine.sensors["tracking"], engine.sensors["exit"],
		engine.motorActual, engine.diverterActual, engine.emergencyStop, engine.jam,
	}
}

func (engine *Engine) currentInputs() []uint16 {
	return []uint16{qualityCode(engine.quality), engine.connectionEpoch, engine.restartCount}
}

func qualityCode(quality string) uint16 {
	switch quality {
	case "fresh":
		return 1
	case "stale":
		return 2
	case "unknown":
		return 3
	default:
		return 4
	}
}

func (engine *Engine) schedule(signal string, value bool, delayMS int64, generation uint64, correlationID string) {
	engine.order++
	heap.Push(&engine.queue, scheduledEvent{
		atMS: engine.nowMS + delayMS, priority: 10, order: engine.order,
		signal: signal, value: value, generation: generation, correlationID: correlationID,
	})
}

func (engine *Engine) applyDueEvents() {
	for engine.queue.Len() > 0 && engine.queue[0].atMS <= engine.nowMS {
		event := heap.Pop(&engine.queue).(scheduledEvent)
		if event.generation != engine.generation[event.signal] {
			continue
		}
		switch event.signal {
		case "motor_run_request":
			actual := event.value && !engine.emergencyStop && !engine.jam
			engine.motorActual = actual
			if event.value && !actual {
				engine.forceSafeStop(engine.activeSafetyReason(), event.correlationID)
			}
			engine.record("actuator_changed", event.correlationID, map[string]any{"signal": event.signal, "actual": actual})
		case "diverter_exception_request":
			engine.diverterActual = event.value && !engine.emergencyStop
			engine.record("actuator_changed", event.correlationID, map[string]any{"signal": event.signal, "actual": engine.diverterActual})
		}
	}
}

func (engine *Engine) moveItems(durationMS int64, correlationID string) {
	if !engine.motorActual || engine.emergencyStop || engine.jam {
		engine.updateSensors(correlationID)
		return
	}
	ids := slices.Sorted(maps.Keys(engine.items))
	for _, id := range ids {
		item := engine.items[id]
		item.PositionMM += item.VelocityMMPerSecond * float64(durationMS) / 1000
		if item.PositionMM < engine.profile.Topology.LineLengthMM {
			continue
		}
		exit := "normal"
		if engine.diverterActual {
			exit = "exception"
		}
		engine.record("item_exited", correlationID, map[string]any{
			"itemId": item.ID, "exit": exit, "expectedExit": item.ExpectedExit,
			"positionMm": item.PositionMM,
		})
		delete(engine.items, id)
	}
	engine.stopForCollision(correlationID)
	engine.updateSensors(correlationID)
}

func (engine *Engine) stopForCollision(correlationID string) {
	items := slices.Collect(maps.Values(engine.items))
	slices.SortFunc(items, func(left, right *itemState) int {
		if byPosition := cmp.Compare(right.PositionMM, left.PositionMM); byPosition != 0 {
			return byPosition
		}
		return cmp.Compare(left.ID, right.ID)
	})
	for index := 1; index < len(items); index++ {
		ahead := items[index-1]
		behind := items[index]
		aheadRear := ahead.PositionMM - ahead.LengthMM
		gap := aheadRear - behind.PositionMM
		if gap > 0 {
			continue
		}
		behind.PositionMM = min(behind.PositionMM, aheadRear)
		engine.jam = true
		engine.record("collision_risk", correlationID, map[string]any{
			"leadingItemId": ahead.ID, "trailingItemId": behind.ID, "gapMm": gap,
		})
		engine.forceSafeStop("collision_risk", correlationID)
		return
	}
}

func (engine *Engine) updateSensors(correlationID string) {
	for _, sensor := range engine.profile.Topology.Sensors {
		active := false
		forced := false
		if value, exists := engine.stuckSensor[sensor.ID]; exists {
			active = value
			forced = true
		} else {
			for _, item := range engine.items {
				rear := item.PositionMM - item.LengthMM
				if item.PositionMM >= sensor.PositionMM && rear <= sensor.PositionMM {
					active = true
					break
				}
			}
		}
		if engine.sensors[sensor.ID] == active {
			continue
		}
		engine.sensors[sensor.ID] = active
		engine.record("sensor_edge", correlationID, map[string]any{
			"sensor": sensor.ID, "active": active, "forced": forced,
		})
	}
}

func (engine *Engine) forceSafeStop(reason, correlationID string) {
	wasActive := engine.motorActual || engine.motorRequested
	engine.motorActual = false
	engine.motorRequested = false
	engine.watchdogDeadline = -1
	if wasActive {
		engine.generation["motor_run_request"]++
		engine.record("safety_stop", correlationID, map[string]any{"reason": reason})
		engine.record("actuator_changed", correlationID, map[string]any{"signal": "motor_run_request", "actual": false})
	}
}

func (engine *Engine) activeSafetyReason() string {
	if engine.emergencyStop {
		return "emergency_stop"
	}
	if engine.jam {
		return "jam"
	}
	return "interlock"
}

func (engine *Engine) zoneOccupancy() map[string][]string {
	occupancy := make(map[string][]string, len(engine.profile.Topology.Zones))
	for _, zone := range engine.profile.Topology.Zones {
		occupancy[zone.ID] = []string{}
		for _, item := range engine.items {
			rear := item.PositionMM - item.LengthMM
			if item.PositionMM >= zone.StartMM && rear < zone.EndMM {
				occupancy[zone.ID] = append(occupancy[zone.ID], item.ID)
			}
		}
		slices.Sort(occupancy[zone.ID])
	}
	return occupancy
}

func intervalsTouchOrOverlap(leftFront, leftLength, rightFront, rightLength float64) bool {
	leftRear := leftFront - leftLength
	rightRear := rightFront - rightLength
	return leftFront >= rightRear && rightFront >= leftRear
}

func (engine *Engine) record(kind, correlationID string, payload map[string]any) {
	if engine.sink == nil {
		return
	}
	engine.sink(Event{
		TimeMS: engine.nowMS, Component: "conveyor-plant", Kind: kind,
		CorrelationID: correlationID, Payload: payload,
	})
}

type scheduledEvent struct {
	atMS          int64
	priority      int64
	order         int64
	signal        string
	value         bool
	generation    uint64
	correlationID string
}

type eventQueue []scheduledEvent

func (queue eventQueue) Len() int { return len(queue) }

func (queue eventQueue) Less(left, right int) bool {
	if queue[left].atMS != queue[right].atMS {
		return queue[left].atMS < queue[right].atMS
	}
	if queue[left].priority != queue[right].priority {
		return queue[left].priority < queue[right].priority
	}
	return queue[left].order < queue[right].order
}

func (queue eventQueue) Swap(left, right int) { queue[left], queue[right] = queue[right], queue[left] }

func (queue *eventQueue) Push(value any) { *queue = append(*queue, value.(scheduledEvent)) }

func (queue *eventQueue) Pop() any {
	old := *queue
	last := old[len(old)-1]
	*queue = old[:len(old)-1]
	return last
}
